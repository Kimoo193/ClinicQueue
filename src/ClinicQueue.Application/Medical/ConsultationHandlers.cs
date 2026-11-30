using System.Text.Json;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Queue.Notifications;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Medical;
using ClinicQueue.Domain.Queue;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Medical;

public sealed record GetConsultationContextQuery(
    Guid ClinicId,
    Guid AppointmentId,
    Guid ActorUserId,
    ClinicRole ActorRole);

public sealed record UpsertConsultationCommand(
    Guid ClinicId,
    Guid AppointmentId,
    Guid ActorUserId,
    ClinicRole ActorRole,
    string? Diagnosis,
    string? Notes,
    IReadOnlyList<ConsultationPrescriptionInput> Prescriptions);

public sealed record UpdatePinnedNoteCommand(
    Guid ClinicId,
    Guid AppointmentId,
    Guid ActorUserId,
    ClinicRole ActorRole,
    string? PinnedNote);

public interface IUpdatePinnedNoteHandler
{
    Task<PinnedNoteResponse> HandleAsync(
        UpdatePinnedNoteCommand command,
        CancellationToken cancellationToken = default);
}

public interface IGetConsultationContextHandler
{
    Task<ConsultationContextDto> HandleAsync(
        GetConsultationContextQuery query,
        CancellationToken cancellationToken = default);
}

public interface IUpsertConsultationHandler
{
    Task<ConsultationVisitDto> HandleAsync(
        UpsertConsultationCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Read side of the doctor consultation screen: identity, allergy, current note/prescription draft,
/// and this patient's visit history for the clinic. Clinical read only (Doctor or ClinicOwner, FR-085).
/// </summary>
public sealed class GetConsultationContextHandler : IGetConsultationContextHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public GetConsultationContextHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<ConsultationContextDto> HandleAsync(
        GetConsultationContextQuery query,
        CancellationToken cancellationToken = default)
    {
        MedicalAccessPolicy.EnsureCanRead(query.ActorRole);

        var appointment = await _db.Appointments.AsNoTracking()
            .FirstOrDefaultAsync(
                a => a.Id == query.AppointmentId && a.ClinicId == query.ClinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        string? patientLabel = null;
        string? fullName = null;
        DateOnly? dateOfBirth = null;
        string? allergies = null;
        string? pinnedNote = null;

        if (appointment.PatientMembershipId is { } membershipId)
        {
            patientLabel = await _db.ClinicMemberships.AsNoTracking()
                .Where(m => m.Id == membershipId)
                .Join(
                    _db.Users.AsNoTracking(),
                    m => m.UserId,
                    u => u.Id,
                    (m, u) => u.EmailOrPhone)
                .FirstOrDefaultAsync(cancellationToken);

            var profile = await _db.PatientProfiles.AsNoTracking()
                .FirstOrDefaultAsync(p => p.ClinicMembershipId == membershipId, cancellationToken);
            if (profile is not null)
            {
                fullName = profile.FullName;
                dateOfBirth = profile.DateOfBirth;
                allergies = profile.Allergies;
                pinnedNote = profile.PinnedNote;
            }
        }

        var visitsForPatient = appointment.PatientMembershipId is { } mid
            ? await _db.Visits.AsNoTracking()
                .Include(v => v.Prescriptions)
                .Where(v => v.ClinicId == query.ClinicId
                            && v.Appointment.PatientMembershipId == mid)
                .OrderByDescending(v => v.CreatedAt)
                .ToListAsync(cancellationToken)
            : await _db.Visits.AsNoTracking()
                .Include(v => v.Prescriptions)
                .Where(v => v.ClinicId == query.ClinicId && v.AppointmentId == appointment.Id)
                .ToListAsync(cancellationToken);

        var currentVisit = visitsForPatient.FirstOrDefault(v => v.AppointmentId == appointment.Id);
        var history = visitsForPatient
            .Where(v => v.Id != currentVisit?.Id)
            .Select(ToDto)
            .ToList();

        // FR-087: every disclosed medical record is audit-logged, one entry per visit.
        foreach (var visit in visitsForPatient)
        {
            _audit.Append(
                query.ClinicId,
                query.ActorUserId,
                "VisitRead",
                nameof(Visit),
                visit.Id,
                JsonSerializer.Serialize(
                    new { role = query.ActorRole.ToString(), viaConsultation = true },
                    QueueNotificationRules.CamelCaseJson));
        }

        await _db.SaveChangesAsync(cancellationToken);

        return new ConsultationContextDto(
            appointment.Id,
            appointment.TemporaryNumber,
            appointment.RealNumber,
            appointment.Type.ToString(),
            appointment.Status.ToString(),
            patientLabel,
            fullName,
            dateOfBirth,
            allergies,
            pinnedNote,
            currentVisit is null ? null : ToDto(currentVisit),
            history);
    }

    internal static ConsultationVisitDto ToDto(Visit visit) =>
        new(
            visit.Id,
            visit.CreatedAt,
            visit.Diagnosis,
            visit.Notes,
            VisitMapping.MapPrescriptions(visit.Prescriptions));
}

/// <summary>
/// Write side: creates-or-updates the visit's note and replaces its prescription list in one call.
/// Only the treating Doctor may write; ClinicOwner is read-only (Clarification Q4, FR-085).
/// </summary>
public sealed class UpsertConsultationHandler : IUpsertConsultationHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public UpsertConsultationHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<ConsultationVisitDto> HandleAsync(
        UpsertConsultationCommand command,
        CancellationToken cancellationToken = default)
    {
        var appointment = await _db.Appointments
            .FirstOrDefaultAsync(
                a => a.Id == command.AppointmentId && a.ClinicId == command.ClinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        if (appointment.Status is not (AppointmentStatus.Inside
            or AppointmentStatus.Completed
            or AppointmentStatus.Present))
        {
            throw new InvalidOperationException(
                "A consultation can only be recorded for a present, inside, or completed appointment.");
        }

        var visit = await _db.Visits
            .Include(v => v.Prescriptions)
            .FirstOrDefaultAsync(
                v => v.AppointmentId == appointment.Id && v.ClinicId == command.ClinicId,
                cancellationToken);

        string auditAction;
        if (visit is null)
        {
            MedicalAccessPolicy.EnsureCanCreate(command.ActorRole);
            visit = new Visit
            {
                ClinicId = command.ClinicId,
                AppointmentId = appointment.Id,
                TreatingDoctorUserId = command.ActorUserId,
            };
            _db.Visits.Add(visit);
            auditAction = "VisitCreate";
        }
        else
        {
            MedicalAccessPolicy.EnsureCanWrite(
                command.ActorRole,
                command.ActorUserId,
                visit.TreatingDoctorUserId);
            auditAction = "VisitUpdate";

            // Replace the whole list: the screen always submits the full set of lines.
            if (visit.Prescriptions.Count > 0)
            {
                _db.Prescriptions.RemoveRange(visit.Prescriptions);
                visit.Prescriptions.Clear();
            }
        }

        visit.Diagnosis = command.Diagnosis?.Trim() ?? string.Empty;
        visit.Notes = command.Notes?.Trim() ?? string.Empty;

        foreach (var line in command.Prescriptions.Where(l => !string.IsNullOrWhiteSpace(l.Drug)))
        {
            var prescription = new Prescription
            {
                ClinicId = command.ClinicId,
                VisitId = visit.Id,
                Drug = line.Drug.Trim(),
                Dose = line.Dose?.Trim() ?? string.Empty,
                Frequency = line.Frequency?.Trim() ?? string.Empty,
                Duration = line.Duration?.Trim() ?? string.Empty,
            };
            visit.Prescriptions.Add(prescription);
            _db.Prescriptions.Add(prescription);
        }

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            auditAction,
            nameof(Visit),
            visit.Id,
            JsonSerializer.Serialize(
                new { appointmentId = appointment.Id, prescriptionLines = visit.Prescriptions.Count },
                QueueNotificationRules.CamelCaseJson));

        await _db.SaveChangesAsync(cancellationToken);

        return GetConsultationContextHandler.ToDto(visit);
    }
}

/// <summary>
/// Sets the doctor's pinned note on the patient's per-clinic profile (FR-131). Patient-level, not
/// visit-level, so it is independent of the consultation save and can be written before a visit exists.
/// Doctor only; ClinicOwner stays read-only (FR-085).
/// </summary>
public sealed class UpdatePinnedNoteHandler : IUpdatePinnedNoteHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public UpdatePinnedNoteHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<PinnedNoteResponse> HandleAsync(
        UpdatePinnedNoteCommand command,
        CancellationToken cancellationToken = default)
    {
        MedicalAccessPolicy.EnsureCanCreate(command.ActorRole);

        var membershipId = await _db.Appointments.AsNoTracking()
            .Where(a => a.Id == command.AppointmentId && a.ClinicId == command.ClinicId)
            .Select(a => new { a.PatientMembershipId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        if (membershipId.PatientMembershipId is not { } patientMembershipId)
        {
            throw new InvalidOperationException("A pinned note requires a patient with a clinic membership.");
        }

        var profile = await _db.PatientProfiles
            .FirstOrDefaultAsync(
                p => p.ClinicMembershipId == patientMembershipId && p.ClinicId == command.ClinicId,
                cancellationToken);
        if (profile is null)
        {
            profile = new PatientProfile
            {
                ClinicId = command.ClinicId,
                ClinicMembershipId = patientMembershipId,
            };
            _db.PatientProfiles.Add(profile);
        }

        profile.PinnedNote = string.IsNullOrWhiteSpace(command.PinnedNote)
            ? null
            : command.PinnedNote.Trim();

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            "PinnedNoteUpdate",
            nameof(PatientProfile),
            profile.Id,
            JsonSerializer.Serialize(
                new { appointmentId = command.AppointmentId, cleared = profile.PinnedNote is null },
                QueueNotificationRules.CamelCaseJson));

        await _db.SaveChangesAsync(cancellationToken);

        return new PinnedNoteResponse(profile.PinnedNote);
    }
}
