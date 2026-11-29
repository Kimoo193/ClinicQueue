using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Queue;

namespace ClinicQueue.Application.Queue.Booking;

/// <summary>Shared urgency state transitions (FR-110–116).</summary>
public static class UrgencyWorkflow
{
    public static void ApplyPatientRequest(
        Appointment appointment,
        PriorityMode mode,
        bool possibleUrgentFlag)
    {
        appointment.PossibleUrgentFlag = possibleUrgentFlag;
        appointment.UrgencyRequested = possibleUrgentFlag;

        if (!possibleUrgentFlag)
        {
            appointment.UrgencyStatus = UrgencyStatus.None;
            appointment.Type = AppointmentType.Normal;
            return;
        }

        switch (mode)
        {
            case PriorityMode.RequestWithApproval:
                appointment.UrgencyStatus = UrgencyStatus.Pending;
                appointment.Type = AppointmentType.Normal;
                break;
            case PriorityMode.NormalOnly:
            case PriorityMode.ReceptionOnly:
                throw new UrgencyRequestRejectedException();
        }
    }

    public static void EnsureReceptionMayAssignUrgent(PriorityMode mode)
    {
        if (mode == PriorityMode.NormalOnly)
        {
            throw new UrgencyRequestRejectedException(
                "Urgent appointments are disabled for this clinic (NormalOnly).");
        }
    }

    public static void ApplyReceptionUrgent(Appointment appointment, Guid actorUserId)
    {
        appointment.Type = AppointmentType.Urgent;
        appointment.UrgencyStatus = UrgencyStatus.Approved;
        appointment.UrgencyDecidedBy = actorUserId;
        appointment.UrgencyDecidedAt = DateTime.UtcNow;
        appointment.UrgencyRejectReason = null;
    }

    public static void ApplyReceptionUrgentAssignment(
        Appointment appointment,
        Guid actorUserId,
        DateTime decidedAt,
        PriorityMode mode)
    {
        EnsureReceptionMayAssignUrgent(mode);
        appointment.Type = AppointmentType.Urgent;
        appointment.UrgencyStatus = UrgencyStatus.Approved;
        appointment.UrgencyDecidedBy = actorUserId;
        appointment.UrgencyDecidedAt = decidedAt;
        appointment.UrgencyRejectReason = null;
    }

    public static void ClearReceptionUrgent(Appointment appointment)
    {
        ApplyReceptionNormal(appointment);
    }

    public static void ApplyReceptionNormal(Appointment appointment)
    {
        appointment.Type = AppointmentType.Normal;
        if (appointment.UrgencyStatus is UrgencyStatus.Pending or UrgencyStatus.Approved)
        {
            appointment.UrgencyStatus = UrgencyStatus.None;
        }
    }
}

public sealed class UrgencyRequestRejectedException : Exception
{
    public UrgencyRequestRejectedException(string? message = null)
        : base(message ?? "Urgency requests are not accepted for this clinic's priority mode.")
    {
    }
}
