namespace ClinicQueue.Domain.Identity;

/// <summary>Per-clinic urgency policy (FR-110).</summary>
public enum PriorityMode
{
    /// <summary>No urgent type — pure arrival order; 2:1 inert.</summary>
    NormalOnly = 0,

    /// <summary>Patient may request urgent; reception approves/rejects. Default.</summary>
    RequestWithApproval = 1,

    /// <summary>Only reception may mark urgent; patient request rejected server-side.</summary>
    ReceptionOnly = 2,
}
