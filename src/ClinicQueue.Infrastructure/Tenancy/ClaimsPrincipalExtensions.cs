using System.Security.Claims;

namespace ClinicQueue.Infrastructure.Tenancy;

/// <summary>
/// Single source of truth for reading the tenant/actor claims off the signed JWT. Endpoints and
/// hubs must resolve clinic_id and the caller's user id through these — never re-parse the
/// claims inline, so tenant-isolation-adjacent logic (Golden Rule #1, docs/CLAUDE.md) lives in
/// exactly one place.
/// </summary>
public static class ClaimsPrincipalExtensions
{
    public static Guid? ResolveClinicId(this ClaimsPrincipal? principal)
    {
        var raw = principal?.FindFirstValue(JwtTenantProvider.ClinicIdClaimType);
        return Guid.TryParse(raw, out var clinicId) ? clinicId : null;
    }

    public static Guid? ResolveUserId(this ClaimsPrincipal? principal)
    {
        var raw = principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? principal?.FindFirstValue("sub");
        return Guid.TryParse(raw, out var userId) ? userId : null;
    }
}
