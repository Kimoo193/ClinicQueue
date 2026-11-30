using System.Security.Cryptography;
using System.Text;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Common;
using ClinicQueue.Domain.Identity;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Identity;

/// <summary>
/// Redeemable staff invitations (T116). The owner creates an invitation bound to (clinic, role) and hands the
/// raw code to the right person; whoever redeems it gets the membership. Staff are never matched to accounts
/// by email or phone, so nobody can pre-claim someone else's identifier. 256-bit URL-safe code, only its
/// SHA-256 hash is stored, the raw value is returned once and never logged.
/// </summary>
public static class StaffInvitationCodes
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(72);

    public const string InvalidMessage = "Invalid or expired invitation code";

    public const string IdentifierTakenMessage =
        "This email or phone is already registered. Sign in and redeem the invitation, or use a different email or phone for your staff login.";

    public static string NewCode() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw.Trim())));

    public static string LinkPath(string rawCode) => $"/join-staff?code={rawCode}";
}

public sealed record CreateStaffInvitationCommand(Guid ClinicId, Guid ActorUserId, ClinicRole Role, string? DisplayName);

/// <summary>The raw code and link exist only in this result; they cannot be recovered afterwards.</summary>
public sealed record StaffInvitationIssued(
    Guid InvitationId,
    string Role,
    string? DisplayName,
    string Code,
    string Link,
    DateTime ExpiresAt);

public sealed record StaffInvitationDto(
    Guid InvitationId,
    string Role,
    string? DisplayName,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    bool Expired);

public sealed record RevokeStaffInvitationCommand(Guid ClinicId, Guid ActorUserId, Guid InvitationId);

public sealed record RedeemNewStaffInvitationCommand(string Code, string EmailOrPhone, string Password, string TermsVersion);

public sealed record RedeemStaffInvitationCommand(string Code, Guid UserId);

public sealed record StaffInvitationRedeemed(Guid UserId, Guid ClinicId, string Role);

public sealed record StaffInvitationPreview(string ClinicName, string Role);

public sealed record CreateStaffInvitationRequest(string? Name);

public sealed record RedeemNewStaffInvitationRequest(
    string Code,
    string EmailOrPhone,
    string Password,
    bool AcceptTerms = false,
    string? TermsVersion = null);

public sealed record RedeemStaffInvitationRequest(string Code);

public sealed class CreateStaffInvitationRequestValidator : AbstractValidator<CreateStaffInvitationRequest>
{
    public CreateStaffInvitationRequestValidator() => RuleFor(x => x.Name).MaximumLength(200);
}

public sealed class RedeemNewStaffInvitationRequestValidator : AbstractValidator<RedeemNewStaffInvitationRequest>
{
    public RedeemNewStaffInvitationRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(200);
        RuleFor(x => x.EmailOrPhone).NotEmpty().MaximumLength(320);
        this.RequireNewPassword(x => x.Password);
        this.RequireAcceptance(x => x.AcceptTerms, x => x.TermsVersion);
    }
}

public sealed class RedeemStaffInvitationRequestValidator : AbstractValidator<RedeemStaffInvitationRequest>
{
    public RedeemStaffInvitationRequestValidator() => RuleFor(x => x.Code).NotEmpty().MaximumLength(200);
}

/// <summary>Wrong, expired, revoked, redeemed or unknown code: deliberately one generic outcome (maps to 400).</summary>
public sealed class InvalidStaffInvitationException() : Exception(StaffInvitationCodes.InvalidMessage);

/// <summary>The email/phone chosen for a new staff account already exists (maps to 409).</summary>
public sealed class StaffIdentifierTakenException() : Exception(StaffInvitationCodes.IdentifierTakenMessage);

/// <summary>The signed-in user already holds this role in the inviting clinic (maps to 409).</summary>
public sealed class AlreadyStaffMemberException() : Exception("You are already a member of this clinic with this role.");

public interface ICreateStaffInvitationHandler
{
    Task<StaffInvitationIssued> HandleAsync(CreateStaffInvitationCommand command, CancellationToken cancellationToken = default);
}

public interface IListStaffInvitationsHandler
{
    Task<IReadOnlyList<StaffInvitationDto>> HandleAsync(Guid clinicId, CancellationToken cancellationToken = default);
}

public interface IRevokeStaffInvitationHandler
{
    Task HandleAsync(RevokeStaffInvitationCommand command, CancellationToken cancellationToken = default);
}

public interface IReissueStaffInvitationHandler
{
    Task<StaffInvitationIssued> HandleAsync(RevokeStaffInvitationCommand command, CancellationToken cancellationToken = default);
}

public interface IRedeemNewStaffInvitationHandler
{
    Task<StaffInvitationRedeemed> HandleAsync(RedeemNewStaffInvitationCommand command, CancellationToken cancellationToken = default);
}

public interface IRedeemStaffInvitationHandler
{
    Task<StaffInvitationRedeemed> HandleAsync(RedeemStaffInvitationCommand command, CancellationToken cancellationToken = default);
}

public interface IPreviewStaffInvitationHandler
{
    /// <summary>Clinic name and role for a valid code only; null for any other outcome.</summary>
    Task<StaffInvitationPreview?> HandleAsync(string code, CancellationToken cancellationToken = default);
}

internal static class StaffInvitationFactory
{
    public static (StaffInvitation Invitation, string Code) Create(
        Guid clinicId, Guid actorUserId, ClinicRole role, string? displayName)
    {
        StaffRoles.EnsureStaffRole(role);
        var code = StaffInvitationCodes.NewCode();
        var invitation = new StaffInvitation
        {
            ClinicId = clinicId,
            Role = role,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            CodeHash = StaffInvitationCodes.Hash(code),
            ExpiresAt = DateTime.UtcNow + StaffInvitationCodes.Lifetime,
            CreatedByUserId = actorUserId,
        };
        return (invitation, code);
    }

    public static StaffInvitationIssued ToIssued(StaffInvitation invitation, string code) =>
        new(
            invitation.Id,
            invitation.Role.ToString(),
            invitation.DisplayName,
            code,
            StaffInvitationCodes.LinkPath(code),
            invitation.ExpiresAt);
}

public sealed class CreateStaffInvitationHandler : ICreateStaffInvitationHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public CreateStaffInvitationHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<StaffInvitationIssued> HandleAsync(
        CreateStaffInvitationCommand command,
        CancellationToken cancellationToken = default)
    {
        var (invitation, code) = StaffInvitationFactory.Create(
            command.ClinicId, command.ActorUserId, command.Role, command.DisplayName);
        _db.StaffInvitations.Add(invitation);
        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            $"staff_invitation.{command.Role.ToString().ToLowerInvariant()}.created",
            nameof(StaffInvitation),
            invitation.Id);
        await _db.SaveChangesAsync(cancellationToken);
        return StaffInvitationFactory.ToIssued(invitation, code);
    }
}

public sealed class ListStaffInvitationsHandler : IListStaffInvitationsHandler
{
    private readonly IAppDbContext _db;

    public ListStaffInvitationsHandler(IAppDbContext db) => _db = db;

    public async Task<IReadOnlyList<StaffInvitationDto>> HandleAsync(
        Guid clinicId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        return await _db.StaffInvitations.AsNoTracking()
            .Where(i => i.ClinicId == clinicId && i.RedeemedAt == null && i.RevokedAt == null)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new StaffInvitationDto(
                i.Id, i.Role.ToString(), i.DisplayName, i.CreatedAt, i.ExpiresAt, i.ExpiresAt <= now))
            .Take(100)
            .ToListAsync(cancellationToken);
    }
}

public sealed class RevokeStaffInvitationHandler : IRevokeStaffInvitationHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public RevokeStaffInvitationHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task HandleAsync(RevokeStaffInvitationCommand command, CancellationToken cancellationToken = default)
    {
        var invitation = await _db.StaffInvitations.FirstOrDefaultAsync(
                i => i.Id == command.InvitationId && i.ClinicId == command.ClinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Staff invitation not found.");

        if (invitation.RedeemedAt is not null)
        {
            throw new InvalidOperationException("This invitation has already been redeemed.");
        }

        if (invitation.RevokedAt is not null)
        {
            return;
        }

        invitation.RevokedAt = DateTime.UtcNow;
        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            "staff_invitation.revoked",
            nameof(StaffInvitation),
            invitation.Id);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Revokes a pending invitation and issues a fresh one for the same role and label, in one save.</summary>
public sealed class ReissueStaffInvitationHandler : IReissueStaffInvitationHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public ReissueStaffInvitationHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<StaffInvitationIssued> HandleAsync(
        RevokeStaffInvitationCommand command,
        CancellationToken cancellationToken = default)
    {
        var old = await _db.StaffInvitations.FirstOrDefaultAsync(
                i => i.Id == command.InvitationId && i.ClinicId == command.ClinicId,
                cancellationToken)
            ?? throw new InvalidOperationException("Staff invitation not found.");

        if (old.RedeemedAt is not null)
        {
            throw new InvalidOperationException("This invitation has already been redeemed.");
        }

        old.RevokedAt ??= DateTime.UtcNow;
        var (invitation, code) = StaffInvitationFactory.Create(command.ClinicId, command.ActorUserId, old.Role, old.DisplayName);
        _db.StaffInvitations.Add(invitation);
        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            "staff_invitation.reissued",
            nameof(StaffInvitation),
            invitation.Id,
            $"{{\"replaced\":\"{old.Id}\"}}");
        await _db.SaveChangesAsync(cancellationToken);
        return StaffInvitationFactory.ToIssued(invitation, code);
    }
}

/// <summary>
/// Shared redemption steps. Runs on the BYPASSRLS context (the caller has no tenant context for the inviting
/// clinic) inside the caller's transaction: the invitation is claimed with one atomic conditional UPDATE, then
/// the membership is created pinned to the invitation's own ClinicId. Anything that throws before commit
/// rolls the claim back.
/// </summary>
internal static class StaffInvitationRedemption
{
    public static async Task<StaffInvitation> FindRedeemableAsync(
        IPrivilegedDbContext db, string code, DateTime now, CancellationToken cancellationToken)
    {
        var hash = StaffInvitationCodes.Hash(code);
        return await db.StaffInvitations.AsNoTracking().FirstOrDefaultAsync(
                i => i.CodeHash == hash && i.RedeemedAt == null && i.RevokedAt == null && i.ExpiresAt > now,
                cancellationToken)
            ?? throw new InvalidStaffInvitationException();
    }

    public static async Task AttachAsync(
        IPrivilegedDbContext db, StaffInvitation invitation, Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var claimed = await db.StaffInvitations
            .Where(i => i.Id == invitation.Id
                        && i.CodeHash == invitation.CodeHash
                        && i.RedeemedAt == null
                        && i.RevokedAt == null
                        && i.ExpiresAt > now)
            .ExecuteUpdateAsync(
                s => s.SetProperty(i => i.RedeemedAt, now).SetProperty(i => i.RedeemedByUserId, userId),
                cancellationToken);
        if (claimed != 1)
        {
            throw new InvalidStaffInvitationException();
        }

        var membership = await db.ClinicMemberships.FirstOrDefaultAsync(
            m => m.ClinicId == invitation.ClinicId && m.UserId == userId && m.Role == invitation.Role,
            cancellationToken);
        if (membership is null)
        {
            membership = new ClinicMembership
            {
                ClinicId = invitation.ClinicId,
                UserId = userId,
                Role = invitation.Role,
                InvitedByUserId = invitation.CreatedByUserId,
                Status = MembershipStatus.Active,
            };
            if (membership.ClinicId != invitation.ClinicId)
            {
                throw new InvalidOperationException("Staff membership write refused: ClinicId does not match the invitation.");
            }

            db.ClinicMemberships.Add(membership);
        }
        else if (membership.Status == MembershipStatus.Active)
        {
            throw new AlreadyStaffMemberException();
        }
        else
        {
            // A previously revoked member re-invited by the owner.
            membership.Status = MembershipStatus.Active;
            membership.InvitedByUserId = invitation.CreatedByUserId;
        }

        db.AuditLogs.Add(new AuditLog
        {
            ClinicId = invitation.ClinicId,
            ActorUserId = userId,
            Action = $"staff_invitation.{invitation.Role.ToString().ToLowerInvariant()}.redeemed",
            EntityType = nameof(StaffInvitation),
            EntityId = invitation.Id,
            Timestamp = now,
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RedeemNewStaffInvitationHandler : IRedeemNewStaffInvitationHandler
{
    private readonly IPrivilegedDbContext _db;
    private readonly IPasswordHasher _passwordHasher;

    public RedeemNewStaffInvitationHandler(IPrivilegedDbContext db, IPasswordHasher passwordHasher)
    {
        _db = db;
        _passwordHasher = passwordHasher;
    }

    public async Task<StaffInvitationRedeemed> HandleAsync(
        RedeemNewStaffInvitationCommand command,
        CancellationToken cancellationToken = default)
    {
        if (_db is not DbContext ef)
        {
            throw new InvalidOperationException("Staff invitations require an EF Core DbContext.");
        }

        var now = DateTime.UtcNow;
        var identifier = command.EmailOrPhone.Trim().ToLowerInvariant();
        var invitation = await StaffInvitationRedemption.FindRedeemableAsync(_db, command.Code, now, cancellationToken);
        var passwordHash = _passwordHasher.Hash(command.Password);

        await using var tx = await ef.Database.BeginTransactionAsync(cancellationToken);

        // Includes reception-created (offline) records: those identifiers are never reused for staff logins.
        if (await _db.Users.AnyAsync(u => u.EmailOrPhone == identifier, cancellationToken))
        {
            throw new StaffIdentifierTakenException();
        }

        var user = new User
        {
            EmailOrPhone = identifier,
            PasswordHash = passwordHash,
            TermsAcceptedAt = now,
            TermsVersion = command.TermsVersion,
        };
        _db.Users.Add(user);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Lost a race on the unique identifier index.
            throw new StaffIdentifierTakenException();
        }

        await StaffInvitationRedemption.AttachAsync(_db, invitation, user.Id, now, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new StaffInvitationRedeemed(user.Id, invitation.ClinicId, invitation.Role.ToString());
    }
}

public sealed class RedeemStaffInvitationHandler : IRedeemStaffInvitationHandler
{
    private readonly IPrivilegedDbContext _db;

    public RedeemStaffInvitationHandler(IPrivilegedDbContext db) => _db = db;

    public async Task<StaffInvitationRedeemed> HandleAsync(
        RedeemStaffInvitationCommand command,
        CancellationToken cancellationToken = default)
    {
        if (_db is not DbContext ef)
        {
            throw new InvalidOperationException("Staff invitations require an EF Core DbContext.");
        }

        var now = DateTime.UtcNow;
        var invitation = await StaffInvitationRedemption.FindRedeemableAsync(_db, command.Code, now, cancellationToken);

        await using var tx = await ef.Database.BeginTransactionAsync(cancellationToken);
        if (!await _db.Users.AnyAsync(u => u.Id == command.UserId && u.HasAppAccess, cancellationToken))
        {
            throw new InvalidStaffInvitationException();
        }

        await StaffInvitationRedemption.AttachAsync(_db, invitation, command.UserId, now, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new StaffInvitationRedeemed(command.UserId, invitation.ClinicId, invitation.Role.ToString());
    }
}

public sealed class PreviewStaffInvitationHandler : IPreviewStaffInvitationHandler
{
    private readonly IPrivilegedDbContext _db;

    public PreviewStaffInvitationHandler(IPrivilegedDbContext db) => _db = db;

    public async Task<StaffInvitationPreview?> HandleAsync(string code, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var hash = StaffInvitationCodes.Hash(code);
        var found = await _db.StaffInvitations.AsNoTracking()
            .Where(i => i.CodeHash == hash && i.RedeemedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
            .Join(_db.Clinics, i => i.ClinicId, c => c.Id, (i, c) => new { c.Name, i.Role })
            .FirstOrDefaultAsync(cancellationToken);
        return found is null ? null : new StaffInvitationPreview(found.Name, found.Role.ToString());
    }
}
