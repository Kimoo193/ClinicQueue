namespace ClinicQueue.Domain.Queue;

/// <summary>Urgency decision state machine (FR-112–116). Type=Urgent iff Approved.</summary>
public enum UrgencyStatus
{
    None = 0,
    Pending = 1,
    Approved = 2,
    Rejected = 3,
}
