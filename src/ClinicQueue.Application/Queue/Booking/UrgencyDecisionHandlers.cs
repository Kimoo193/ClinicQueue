using System.Text.Json;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Identity.Patients;
using ClinicQueue.Application.Queue.Notifications;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Notifications;
using ClinicQueue.Domain.Queue;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Queue.Booking;

public sealed record ApproveUrgencyCommand(
    Guid AppointmentId,
    Guid ClinicId,
    Guid ActorUserId);

public sealed record RejectUrgencyCommand(
    Guid AppointmentId,
    Guid ClinicId,
    Guid ActorUserId,
    string? Reason);

public sealed record UrgencyDecisionResult(
    Guid AppointmentId,
    string Type,
    string UrgencyStatus);

public interface IApproveUrgencyHandler
{
    Task<UrgencyDecisionResult> HandleAsync(
        ApproveUrgencyCommand command,
        CancellationToken cancellationToken = default);
}

public interface IRejectUrgencyHandler
{
    Task<UrgencyDecisionResult> HandleAsync(
        RejectUrgencyCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>Reception approves a pending urgency request (FR-113, FR-116).</summary>
public sealed class ApproveUrgencyHandler : IApproveUrgencyHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public ApproveUrgencyHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<UrgencyDecisionResult> HandleAsync(
        ApproveUrgencyCommand command,
        CancellationToken cancellationToken = default)
    {
        var appointment = await LoadPendingAsync(
            command.AppointmentId, command.ClinicId, cancellationToken);

        var decidedAt = DateTime.UtcNow;
        appointment.Type = AppointmentType.Urgent;
        appointment.UrgencyStatus = UrgencyStatus.Approved;
        appointment.UrgencyDecidedBy = command.ActorUserId;
        appointment.UrgencyDecidedAt = decidedAt;
        appointment.UrgencyRejectReason = null;

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            "UrgencyApprove",
            nameof(Appointment),
            appointment.Id,
            JsonSerializer.Serialize(new
            {
                urgencyStatus = UrgencyStatus.Approved.ToString(),
                type = AppointmentType.Urgent.ToString()
            }, QueueNotificationRules.CamelCaseJson));

        await EnqueueDecisionNotificationAsync(
            appointment, approved: true, reason: null, cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return new UrgencyDecisionResult(
            appointment.Id,
            appointment.Type.ToString(),
            appointment.UrgencyStatus.ToString());
    }

    private async Task<Appointment> LoadPendingAsync(
        Guid appointmentId,
        Guid clinicId,
        CancellationToken cancellationToken)
    {
        var appointment = await _db.Appointments
            .FirstOrDefaultAsync(
                a => a.Id == appointmentId && a.ClinicId == clinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        if (appointment.UrgencyStatus != UrgencyStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Urgency decision requires Pending status (current: {appointment.UrgencyStatus}).");
        }

        if (appointment.Status is AppointmentStatus.Completed
            or AppointmentStatus.Cancelled
            or AppointmentStatus.Absent
            or AppointmentStatus.CarriedOver)
        {
            throw new InvalidOperationException(
                $"Cannot decide urgency for status {appointment.Status}.");
        }

        return appointment;
    }

    private async Task EnqueueDecisionNotificationAsync(
        Appointment appointment,
        bool approved,
        string? reason,
        CancellationToken cancellationToken)
    {
        if (!await AppAccessNotificationGate.RecipientHasAppAccessAsync(
                _db, appointment.BookedByUserId, cancellationToken))
        {
            return;
        }

        _db.OutboxNotifications.Add(new OutboxNotification
        {
            ClinicId = appointment.ClinicId,
            RecipientUserId = appointment.BookedByUserId,
            Type = NotificationType.UrgencyDecision,
            PayloadJson = JsonSerializer.Serialize(new
            {
                appointmentId = appointment.Id,
                approved,
                urgencyStatus = appointment.UrgencyStatus.ToString(),
                type = appointment.Type.ToString(),
                reason
            }, QueueNotificationRules.CamelCaseJson),
            Status = OutboxNotificationStatus.Pending
        });
    }
}

/// <summary>Reception rejects a pending urgency request — booking stays Normal (FR-114).</summary>
public sealed class RejectUrgencyHandler : IRejectUrgencyHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public RejectUrgencyHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<UrgencyDecisionResult> HandleAsync(
        RejectUrgencyCommand command,
        CancellationToken cancellationToken = default)
    {
        var appointment = await _db.Appointments
            .FirstOrDefaultAsync(
                a => a.Id == command.AppointmentId && a.ClinicId == command.ClinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        if (appointment.UrgencyStatus != UrgencyStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Urgency decision requires Pending status (current: {appointment.UrgencyStatus}).");
        }

        if (appointment.Status is AppointmentStatus.Completed
            or AppointmentStatus.Cancelled
            or AppointmentStatus.Absent
            or AppointmentStatus.CarriedOver)
        {
            throw new InvalidOperationException(
                $"Cannot decide urgency for status {appointment.Status}.");
        }

        var reason = string.IsNullOrWhiteSpace(command.Reason)
            ? null
            : command.Reason.Trim();
        if (reason is { Length: > 500 })
        {
            throw new InvalidOperationException("Reject reason must be at most 500 characters.");
        }

        appointment.Type = AppointmentType.Normal;
        appointment.UrgencyStatus = UrgencyStatus.Rejected;
        appointment.UrgencyDecidedBy = command.ActorUserId;
        appointment.UrgencyDecidedAt = DateTime.UtcNow;
        appointment.UrgencyRejectReason = reason;

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            "UrgencyReject",
            nameof(Appointment),
            appointment.Id,
            JsonSerializer.Serialize(new
            {
                urgencyStatus = UrgencyStatus.Rejected.ToString(),
                type = AppointmentType.Normal.ToString(),
                reason
            }, QueueNotificationRules.CamelCaseJson));

        if (await AppAccessNotificationGate.RecipientHasAppAccessAsync(
                _db, appointment.BookedByUserId, cancellationToken))
        {
            _db.OutboxNotifications.Add(new OutboxNotification
            {
                ClinicId = appointment.ClinicId,
                RecipientUserId = appointment.BookedByUserId,
                Type = NotificationType.UrgencyDecision,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    appointmentId = appointment.Id,
                    approved = false,
                    urgencyStatus = UrgencyStatus.Rejected.ToString(),
                    type = AppointmentType.Normal.ToString(),
                    reason
                }, QueueNotificationRules.CamelCaseJson),
                Status = OutboxNotificationStatus.Pending
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
        return new UrgencyDecisionResult(
            appointment.Id,
            appointment.Type.ToString(),
            appointment.UrgencyStatus.ToString());
    }
}
