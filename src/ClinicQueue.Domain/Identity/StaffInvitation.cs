using ClinicQueue.Domain.Common;

namespace ClinicQueue.Domain.Identity;

/// <summary>
/// A redeemable invitation to join a clinic's staff (T116). Bound to (clinic, role); whoever holds the raw
/// code gets the membership, because the owner hands it to the right person. Only the code's SHA-256 hash is stored.
/// </summary>
public class StaffInvitation : ClinicScopedEntity
{
    /// <summary>Receptionist or Doctor.</summary>
    public ClinicRole Role { get; set; }

    /// <summary>Label the owner typed to remember who the invitation is for; never used for matching.</summary>
    public string? DisplayName { get; set; }

    public string CodeHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTime? RedeemedAt { get; set; }

    public Guid? RedeemedByUserId { get; set; }

    public DateTime? RevokedAt { get; set; }
}
