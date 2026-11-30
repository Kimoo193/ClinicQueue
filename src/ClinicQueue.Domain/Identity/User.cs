using ClinicQueue.Domain.Common;

namespace ClinicQueue.Domain.Identity;

/// <summary>
/// Global platform identity — not clinic-scoped (Clarification Q1).
/// </summary>
public class User : BaseEntity
{
    public string EmailOrPhone { get; set; } = string.Empty;

    /// <summary>
    /// BCrypt hash. Nullable: a reception-created (offline) patient has no credentials until the
    /// account is claimed (FR-120/124).
    /// </summary>
    public string? PasswordHash { get; set; }

    public int FailedLoginAttempts { get; set; }

    public DateTime? LockedUntil { get; set; }

    public bool IsSuperAdmin { get; set; }

    /// <summary>
    /// False for a reception-created patient with no login credentials — such a user must never be
    /// sent a notification (FR-122/123). Registered/claimed users are true.
    /// </summary>
    public bool HasAppAccess { get; set; } = true;

    /// <summary>The receptionist who created this offline record, if any (FR-120).</summary>
    public Guid? CreatedByUserId { get; set; }

    /// <summary>SHA-256 hash of a one-time in-clinic account-claim code (FR-124); null when inactive.</summary>
    public string? ClaimTokenHash { get; set; }

    public DateTime? ClaimTokenExpiresAt { get; set; }

    /// <summary>
    /// SHA-256 hash of the one-time setup code an owner hands to invited staff (T116); null when none is active.
    /// Deliberately separate from <see cref="ClaimTokenHash"/> so the patient-claim rules do not apply to staff.
    /// </summary>
    public string? SetupTokenHash { get; set; }

    public DateTime? SetupTokenExpiresAt { get; set; }

    /// <summary>UTC time the person accepted the Privacy Policy and Terms; null if never recorded (pre-existing, reception-created or staff-provisioned accounts).</summary>
    public DateTime? TermsAcceptedAt { get; set; }

    /// <summary>Version of the legal documents accepted (see LegalDocuments.CurrentVersion).</summary>
    public string? TermsVersion { get; set; }

    public ICollection<ClinicMembership> Memberships { get; set; } = new List<ClinicMembership>();

    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();

    public bool IsLocked(DateTime utcNow) =>
        LockedUntil.HasValue && LockedUntil.Value > utcNow;
}
