using System.Security.Cryptography;
using System.Text;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Common;
using ClinicQueue.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Identity;

/// <summary>
/// One-time setup code for invited staff (T116). 256 random bits, URL-safe; only the SHA-256 hash is stored
/// and the raw value is returned once to the owner (never logged).
/// </summary>
public static class StaffSetupTokens
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(72);

    public const string InvalidMessage = "Invalid or expired setup code";

    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    /// <summary>Mints a fresh code on <paramref name="user"/> (replacing any previous one) and returns the raw value.</summary>
    internal static (string Raw, DateTime ExpiresAt) Issue(User user)
    {
        var raw = NewToken();
        var expiresAt = DateTime.UtcNow + Lifetime;
        user.SetupTokenHash = Hash(raw);
        user.SetupTokenExpiresAt = expiresAt;
        return (raw, expiresAt);
    }

    /// <summary>
    /// True when the identity holds a membership (any status) in a clinic other than <paramref name="clinicId"/>.
    /// Memberships are under RLS, so this needs the BYPASSRLS context; only a boolean leaves it.
    /// </summary>
    internal static Task<bool> HasOtherClinicMembershipAsync(
        IPrivilegedDbContext privileged,
        Guid userId,
        Guid clinicId,
        CancellationToken cancellationToken) =>
        privileged.ClinicMemberships.AnyAsync(m => m.UserId == userId && m.ClinicId != clinicId, cancellationToken);

    internal static Task<bool> HasOtherActiveStaffMembershipAsync(
        IPrivilegedDbContext privileged,
        Guid userId,
        Guid excludingMembershipId,
        CancellationToken cancellationToken) =>
        privileged.ClinicMemberships.AnyAsync(
            m => m.UserId == userId
                 && m.Id != excludingMembershipId
                 && m.Status == MembershipStatus.Active
                 && (m.Role == ClinicRole.Receptionist || m.Role == ClinicRole.Doctor),
            cancellationToken);

    public static string LinkPath(string rawToken) => $"/setup?token={rawToken}";
}

public sealed record RegenerateStaffSetupCodeCommand(
    Guid ClinicId,
    Guid ActorUserId,
    Guid MembershipId,
    ClinicRole Role);

public sealed record StaffSetupCodeResult(string SetupToken, string SetupLink, DateTime ExpiresAt);

public sealed record CompleteStaffSetupCommand(string Token, string Password, string TermsVersion);

/// <summary>Wrong, expired, reused or unknown setup code — deliberately one generic outcome (maps to 400).</summary>
public sealed class InvalidStaffSetupException() : Exception(StaffSetupTokens.InvalidMessage);

public interface IRegenerateStaffSetupCodeHandler
{
    Task<StaffSetupCodeResult> HandleAsync(
        RegenerateStaffSetupCodeCommand command,
        CancellationToken cancellationToken = default);
}

public interface ICompleteStaffSetupHandler
{
    Task<Guid> HandleAsync(CompleteStaffSetupCommand command, CancellationToken cancellationToken = default);
}

/// <summary>
/// Re-issues the setup code for a staff member of the caller's clinic who has not set a password yet.
/// The membership lookup carries an explicit ClinicId predicate (and RLS), so an owner of another clinic
/// gets "not found". The previous code is overwritten, hence invalidated.
/// </summary>
public sealed class RegenerateStaffSetupCodeHandler : IRegenerateStaffSetupCodeHandler
{
    private readonly IAppDbContext _db;
    private readonly IPrivilegedDbContext _privileged;
    private readonly IAuditWriter _audit;

    public RegenerateStaffSetupCodeHandler(IAppDbContext db, IPrivilegedDbContext privileged, IAuditWriter audit)
    {
        _db = db;
        _privileged = privileged;
        _audit = audit;
    }

    public async Task<StaffSetupCodeResult> HandleAsync(
        RegenerateStaffSetupCodeCommand command,
        CancellationToken cancellationToken = default)
    {
        StaffRoles.EnsureStaffRole(command.Role);
        var membership = await _db.ClinicMemberships
            .Include(m => m.User)
            .FirstOrDefaultAsync(
                m => m.Id == command.MembershipId
                     && m.ClinicId == command.ClinicId
                     && m.Role == command.Role,
                cancellationToken)
            ?? throw new InvalidOperationException("Staff membership not found.");

        var user = membership.User!;
        if (membership.Status != MembershipStatus.Active)
        {
            throw new InvalidOperationException("This staff membership is not active.");
        }

        if (!string.IsNullOrEmpty(user.PasswordHash) || !user.HasAppAccess)
        {
            throw new InvalidOperationException("This staff member has already completed setup.");
        }

        if (await StaffSetupTokens.HasOtherClinicMembershipAsync(_privileged, user.Id, command.ClinicId, cancellationToken))
        {
            throw new InvalidOperationException("A setup code cannot be issued for this account.");
        }

        var (raw, expiresAt) = StaffSetupTokens.Issue(user);

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            $"membership.{command.Role.ToString().ToLowerInvariant()}.setup_code_regenerated",
            nameof(ClinicMembership),
            membership.Id);

        await _db.SaveChangesAsync(cancellationToken);
        return new StaffSetupCodeResult(raw, StaffSetupTokens.LinkPath(raw), expiresAt);
    }
}

/// <summary>
/// Anonymous completion: sets the password, records Terms acceptance and burns the code. Uses the BYPASSRLS
/// context because the audit rows span the identity's clinics (empty <c>app.current_clinic</c> pre-auth); every
/// row is pinned to a ClinicId from the identity's own memberships. Single use under concurrency: the user
/// row is claimed with one atomic conditional UPDATE (hash matches, unexpired, no password yet) — only the
/// statement that matches a row wins.
/// </summary>
public sealed class CompleteStaffSetupHandler : ICompleteStaffSetupHandler
{
    public const string AuditAction = "StaffSetupCompleted";

    private readonly IPrivilegedDbContext _db;
    private readonly IPasswordHasher _passwordHasher;

    public CompleteStaffSetupHandler(IPrivilegedDbContext db, IPasswordHasher passwordHasher)
    {
        _db = db;
        _passwordHasher = passwordHasher;
    }

    public async Task<Guid> HandleAsync(
        CompleteStaffSetupCommand command,
        CancellationToken cancellationToken = default)
    {
        if (_db is not DbContext ef)
        {
            throw new InvalidOperationException("Staff setup requires an EF Core DbContext.");
        }

        var hash = StaffSetupTokens.Hash(command.Token.Trim());
        var now = DateTime.UtcNow;
        var passwordHash = _passwordHasher.Hash(command.Password);

        await using var tx = await ef.Database.BeginTransactionAsync(cancellationToken);

        var userId = await _db.Users.AsNoTracking()
            .Where(u => u.SetupTokenHash == hash && u.SetupTokenExpiresAt > now)
            .Select(u => (Guid?)u.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidStaffSetupException();

        var claimed = await _db.Users
            .Where(u => u.Id == userId
                        && u.SetupTokenHash == hash
                        && u.SetupTokenExpiresAt > now
                        && u.PasswordHash == null
                        && u.HasAppAccess
                        && _db.ClinicMemberships.Any(m => m.UserId == u.Id
                                                          && m.Status == MembershipStatus.Active
                                                          && (m.Role == ClinicRole.Receptionist || m.Role == ClinicRole.Doctor)))
            .ExecuteUpdateAsync(
                s => s.SetProperty(u => u.PasswordHash, passwordHash)
                    .SetProperty(u => u.SetupTokenHash, (string?)null)
                    .SetProperty(u => u.SetupTokenExpiresAt, (DateTime?)null)
                    .SetProperty(u => u.TermsAcceptedAt, now)
                    .SetProperty(u => u.TermsVersion, command.TermsVersion)
                    .SetProperty(u => u.FailedLoginAttempts, 0)
                    .SetProperty(u => u.LockedUntil, (DateTime?)null),
                cancellationToken);
        if (claimed != 1)
        {
            throw new InvalidStaffSetupException();
        }

        var clinicIds = await _db.ClinicMemberships
            .Where(m => m.UserId == userId)
            .Select(m => m.ClinicId)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var clinicId in clinicIds)
        {
            _db.AuditLogs.Add(new AuditLog
            {
                ClinicId = clinicId,
                ActorUserId = userId,
                Action = AuditAction,
                EntityType = nameof(User),
                EntityId = userId,
                Timestamp = now,
                MetadataJson = "{\"method\":\"setup_code\"}",
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return userId;
    }
}
