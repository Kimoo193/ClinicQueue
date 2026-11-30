using System.Text.Json;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Identity.Patients;
using ClinicQueue.Application.Platform;
using ClinicQueue.Application.Queue.Notifications;
using ClinicQueue.Domain.Notifications;
using ClinicQueue.Domain.Queue;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Queue.Numbering;

public sealed record CallNextCommand(Guid AppointmentId, Guid ClinicId, Guid? ActorUserId = null);

public sealed record CallNextResult(Guid AppointmentId, AppointmentStatus Status);

public interface ICallNextHandler
{
    Task<CallNextResult> HandleAsync(
        CallNextCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Moves a Present (numbered) patient to Inside and enqueues YourTurn (FR-028, FR-072).
/// Auto-completes whoever is currently Inside in the same session first, so at most one
/// patient is ever Inside (T108). Runs under the session row lock (golden rule 4).
/// </summary>
public sealed class CallNextHandler : ICallNextHandler
{
    private readonly IAppDbContext _db;
    private readonly IClinicAccessGate _accessGate;
    private readonly IAuditWriter _audit;

    public CallNextHandler(IAppDbContext db, IClinicAccessGate accessGate, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
        _accessGate = accessGate;
    }

    public async Task<CallNextResult> HandleAsync(
        CallNextCommand command,
        CancellationToken cancellationToken = default)
    {
        await _accessGate.EnsureClinicActiveAsync(command.ClinicId, cancellationToken);

        if (_db is not DbContext ef)
        {
            throw new InvalidOperationException("CallNext requires an EF Core DbContext.");
        }

        await using var tx = await ef.Database.BeginTransactionAsync(cancellationToken);

        var sessionId = await _db.Appointments
            .AsNoTracking()
            .Where(a => a.Id == command.AppointmentId && a.ClinicId == command.ClinicId)
            .Select(a => (Guid?)a.QueueSessionId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        // Serialize concurrent call-next / numbering per session, then read fresh state.
        await QueueSessionLock.AcquireAsync(ef, sessionId, cancellationToken);

        var appointment = await _db.Appointments
            .FirstOrDefaultAsync(
                a => a.Id == command.AppointmentId && a.ClinicId == command.ClinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Appointment not found.");

        if (appointment.Status != AppointmentStatus.Present)
        {
            throw new InvalidOperationException(
                $"Only Present patients can be called (current: {appointment.Status}).");
        }

        if (appointment.RealNumber is null)
        {
            throw new InvalidOperationException(
                "Cannot call a patient who is still waiting for an urgent-ratio real number.");
        }

        var session = await _db.QueueSessions
            .FirstAsync(s => s.Id == appointment.QueueSessionId, cancellationToken);

        if (session.Status == QueueSessionStatus.Paused)
        {
            throw new InvalidOperationException("Queue session is paused.");
        }

        if (session.Status == QueueSessionStatus.Closed)
        {
            throw new InvalidOperationException("Queue session is closed.");
        }

        // One patient Inside at a time: auto-complete the current one(s). No patient notification
        // is sent for completion (no existing "completed" notification flow).
        var previouslyInside = await _db.Appointments
            .Where(a => a.ClinicId == command.ClinicId
                        && a.QueueSessionId == appointment.QueueSessionId
                        && a.Status == AppointmentStatus.Inside
                        && a.Id != appointment.Id)
            .ToListAsync(cancellationToken);

        foreach (var previous in previouslyInside)
        {
            previous.Status = AppointmentStatus.Completed;
            _audit.Append(
                command.ClinicId,
                command.ActorUserId,
                "AppointmentAutoCompleted",
                nameof(Appointment),
                previous.Id,
                JsonSerializer.Serialize(new
                {
                    reason = "callNext",
                    nextAppointmentId = appointment.Id,
                    realNumber = previous.RealNumber
                }, QueueNotificationRules.CamelCaseJson));
        }

        appointment.Status = AppointmentStatus.Inside;
        appointment.CalledAt = DateTime.UtcNow;

        if (await AppAccessNotificationGate.RecipientHasAppAccessAsync(
                _db, appointment.BookedByUserId, cancellationToken))
        {
            _db.OutboxNotifications.Add(new OutboxNotification
            {
                ClinicId = command.ClinicId,
                RecipientUserId = appointment.BookedByUserId,
                Type = NotificationType.YourTurn,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    appointmentId = appointment.Id,
                    realNumber = appointment.RealNumber,
                    instruction = "yourTurn"
                }, QueueNotificationRules.CamelCaseJson),
                Status = OutboxNotificationStatus.Pending
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return new CallNextResult(appointment.Id, appointment.Status);
    }
}
