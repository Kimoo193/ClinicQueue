using System.Text.Json;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Platform;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Queue;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Queue.Booking;

public sealed record OnBehalfBookingCommand(
    Guid ClinicId,
    Guid ReceptionistUserId,
    Guid PatientMembershipId,
    DateOnly Day,
    AppointmentType Type,
    AppointmentMethod Method);

public interface IOnBehalfBookingHandler
{
    Task<CreateAppointmentResult> HandleAsync(
        OnBehalfBookingCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>Receptionist books on behalf of a patient (FR-043); may set Normal/Urgent per PriorityMode.</summary>
public sealed class OnBehalfBookingHandler : IOnBehalfBookingHandler
{
    private readonly ICreateAppointmentHandler _create;
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;
    private readonly TimeProvider _time;

    public OnBehalfBookingHandler(
        ICreateAppointmentHandler create,
        IAppDbContext db,
        IAuditWriter audit,
        TimeProvider? timeProvider = null)
    {
        _create = create;
        _db = db;
        _audit = audit;
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<CreateAppointmentResult> HandleAsync(
        OnBehalfBookingCommand command,
        CancellationToken cancellationToken = default)
    {
        var membership = await _db.ClinicMemberships
            .FirstOrDefaultAsync(
                m => m.Id == command.PatientMembershipId
                     && m.ClinicId == command.ClinicId
                     && m.Role == ClinicRole.Patient
                     && m.Status != MembershipStatus.Restricted,
                cancellationToken)
            ?? throw new InvalidOperationException("Patient membership not found.");

        if (membership.Status != MembershipStatus.Active)
        {
            throw new InvalidOperationException("Booking is restricted for this patient.");
        }

        var clinic = await _db.Clinics.AsNoTracking()
            .FirstAsync(c => c.Id == command.ClinicId, cancellationToken);

        // Reception can always serve people: working hours are not enforced, only audited.
        var outsideWorkingHours = IsOutsideWorkingHours(clinic);

        // Book as the patient (patient-of-record + BookedByUserId = patient) so list/me works.
        var created = await _create.HandleAsync(
            new CreateAppointmentCommand(
                command.ClinicId,
                membership.UserId,
                command.Day,
                command.Method,
                PossibleUrgentFlag: false,
                DependentId: null,
                EnforceWorkingHours: false),
            cancellationToken);

        _audit.Append(
            command.ClinicId,
            command.ReceptionistUserId,
            "OnBehalfBooking",
            nameof(Appointment),
            created.AppointmentId,
            JsonSerializer.Serialize(new
            {
                day = command.Day.ToString("yyyy-MM-dd"),
                method = command.Method.ToString(),
                outsideWorkingHours
            }, AuditJson));
        await _db.SaveChangesAsync(cancellationToken);

        if (command.Type == AppointmentType.Urgent)
        {
            var appointment = await _db.Appointments
                .FirstAsync(a => a.Id == created.AppointmentId, cancellationToken);
            UrgencyWorkflow.ApplyReceptionUrgentAssignment(
                appointment,
                command.ReceptionistUserId,
                DateTime.UtcNow,
                clinic.PriorityMode);
            await _db.SaveChangesAsync(cancellationToken);
        }

        return created;
    }

    private static readonly JsonSerializerOptions AuditJson =
        new(JsonSerializerDefaults.Web);

    private bool IsOutsideWorkingHours(Clinic clinic)
    {
        var hours = ClinicWorkingHours.Parse(clinic.WorkingHoursJson);
        var localNow = ClinicClock.LocalNow(clinic.Timezone, _time.GetUtcNow().UtcDateTime);
        return !hours.IsWithinHours(localNow);
    }
}

public sealed record SetAppointmentTypeCommand(
    Guid AppointmentId,
    Guid ClinicId,
    Guid ActorUserId,
    AppointmentType Type);

public sealed record SetAppointmentTypeResult(Guid AppointmentId, AppointmentType Type);

public interface ISetAppointmentTypeHandler
{
    Task<SetAppointmentTypeResult> HandleAsync(
        SetAppointmentTypeCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>Receptionist/Doctor sets Normal/Urgent (FR-023, FR-111) — patients cannot.</summary>
public sealed class SetAppointmentTypeHandler : ISetAppointmentTypeHandler
{
    private readonly IAppDbContext _db;

    public SetAppointmentTypeHandler(IAppDbContext db) => _db = db;

    public async Task<SetAppointmentTypeResult> HandleAsync(
        SetAppointmentTypeCommand command,
        CancellationToken cancellationToken = default)
    {
        var appointment = await _db.Appointments
            .FirstOrDefaultAsync(
                a => a.Id == command.AppointmentId && a.ClinicId == command.ClinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        if (appointment.Status is AppointmentStatus.Completed
            or AppointmentStatus.Cancelled
            or AppointmentStatus.Absent
            or AppointmentStatus.CarriedOver)
        {
            throw new InvalidOperationException(
                $"Cannot change type for status {appointment.Status}.");
        }

        // Real numbers already assigned keep relative order; type change only affects
        // future injection for not-yet-numbered patients.
        if (appointment.RealNumber is not null && command.Type != appointment.Type)
        {
            throw new InvalidOperationException(
                "Cannot change type after a real number has been assigned.");
        }

        var clinic = await _db.Clinics.AsNoTracking()
            .FirstAsync(c => c.Id == command.ClinicId, cancellationToken);

        if (command.Type == AppointmentType.Urgent)
        {
            UrgencyWorkflow.ApplyReceptionUrgentAssignment(
                appointment,
                command.ActorUserId,
                DateTime.UtcNow,
                clinic.PriorityMode);
        }
        else
        {
            UrgencyWorkflow.ClearReceptionUrgent(appointment);
        }

        await _db.SaveChangesAsync(cancellationToken);
        return new SetAppointmentTypeResult(appointment.Id, appointment.Type);
    }
}
