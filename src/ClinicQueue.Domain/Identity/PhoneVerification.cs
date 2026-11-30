using ClinicQueue.Domain.Common;

namespace ClinicQueue.Domain.Identity;

/// <summary>
/// One SMS one-time code issued to prove possession of a phone number (self-activation of a
/// reception-created account). Global and pre-auth like <see cref="User"/> — NOT clinic-scoped, no RLS.
/// The code itself is never stored, only a keyed hash (see PhoneVerificationCodes).
/// </summary>
public class PhoneVerification : BaseEntity
{
    /// <summary>Normalized phone (same normalization as <c>User.EmailOrPhone</c>).</summary>
    public string Phone { get; set; } = string.Empty;

    /// <summary>Hex HMAC-SHA256 of phone + code under a server-side pepper.</summary>
    public string CodeHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }

    /// <summary>Verification attempts made against this code (wrong or right).</summary>
    public int Attempts { get; set; }

    /// <summary>Set when the code was used, superseded, or burned by too many attempts.</summary>
    public DateTime? ConsumedAt { get; set; }
}
