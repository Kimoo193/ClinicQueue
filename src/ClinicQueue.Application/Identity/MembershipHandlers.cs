using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Identity;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Identity;

public sealed record InviteReceptionistCommand(
    Guid ClinicId,
    Guid ActorUserId,
    string Email,
    string Name,
    ClinicRole Role = ClinicRole.Receptionist);

/// <summary>
/// <see cref="SetupToken"/>/<see cref="SetupLink"/>/<see cref="SetupExpiresAt"/> are present only when
/// <see cref="SetupRequired"/> is true (new or never-set-password user); they are shown to the owner once.
/// </summary>
public sealed record InviteReceptionistResult(
    Guid MembershipId,
    Guid UserId,
    string Name,
    bool SetupRequired = false,
    string? SetupToken = null,
    string? SetupLink = null,
    DateTime? SetupExpiresAt = null,
    bool SetupPendingElsewhere = false);

public sealed record ReceptionistMembershipDto(
    Guid MembershipId,
    Guid UserId,
    string EmailOrPhone,
    string Status,
    DateTime CreatedAt,
    bool SetupPending = false);

public sealed record RevokeReceptionistCommand(
    Guid ClinicId,
    Guid ActorUserId,
    Guid MembershipId,
    ClinicRole Role = ClinicRole.Receptionist);

public sealed record InviteReceptionistRequest(string Email, string Name);

public sealed class InviteReceptionistRequestValidator : AbstractValidator<InviteReceptionistRequest>
{
    public InviteReceptionistRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(320);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
    }
}

public interface IInviteReceptionistHandler
{
    Task<InviteReceptionistResult> HandleAsync(
        InviteReceptionistCommand command,
        CancellationToken cancellationToken = default);
}

public interface IListReceptionistsHandler
{
    Task<IReadOnlyList<ReceptionistMembershipDto>> HandleAsync(
        Guid clinicId,
        CancellationToken cancellationToken = default,
        ClinicRole role = ClinicRole.Receptionist);
}

public interface IRevokeReceptionistHandler
{
    Task HandleAsync(RevokeReceptionistCommand command, CancellationToken cancellationToken = default);
}

/// <summary>
/// ClinicOwner invite / list / revoke staff memberships (FR-015). Defaults to Receptionist; the onboarding
/// wizard also invites the Doctor through the same handlers (only Receptionist and Doctor are valid).
/// </summary>
public sealed class InviteReceptionistHandler : IInviteReceptionistHandler
{
    private readonly IAppDbContext _db;
    private readonly IPrivilegedDbContext _privileged;
    private readonly IAuditWriter _audit;

    public InviteReceptionistHandler(
        IAppDbContext db,
        IPrivilegedDbContext privileged,
        IAuditWriter audit)
    {
        _db = db;
        _privileged = privileged;
        _audit = audit;
    }

    public async Task<InviteReceptionistResult> HandleAsync(
        InviteReceptionistCommand command,
        CancellationToken cancellationToken = default)
    {
        StaffRoles.EnsureStaffRole(command.Role);
        var email = command.Email.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(command.Name))
        {
            throw new InvalidOperationException("Email and name are required.");
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.EmailOrPhone == email, cancellationToken);
        if (user is not null)
        {
            var existing = await _db.ClinicMemberships.AsNoTracking()
                .AnyAsync(
                    m => m.ClinicId == command.ClinicId
                         && m.UserId == user.Id
                         && m.Role == command.Role,
                    cancellationToken);
            if (existing)
            {
                throw new InvalidOperationException($"This user is already a {command.Role.ToString().ToLowerInvariant()} for the clinic.");
            }

            if (!user.HasAppAccess)
            {
                throw new InvalidOperationException("This identity is a clinic-created patient record and cannot be invited as staff.");
            }
        }
        else
        {
            // No password until the invitee completes setup with the one-time code; login rejects a null hash.
            user = new User { EmailOrPhone = email };
            _db.Users.Add(user);
        }

        // A passwordless identity that already belongs to another clinic never gets a code for this clinic:
        // whoever completes setup controls the identity, which would expose the first clinic's data.
        var needsSetup = string.IsNullOrEmpty(user.PasswordHash);
        var sharedWithOtherClinic = needsSetup
            && await StaffSetupTokens.HasOtherClinicMembershipAsync(_privileged, user.Id, command.ClinicId, cancellationToken);
        (string Raw, DateTime ExpiresAt)? setup = needsSetup && !sharedWithOtherClinic
            ? StaffSetupTokens.Issue(user)
            : null;

        var membership = new ClinicMembership
        {
            ClinicId = command.ClinicId,
            UserId = user.Id,
            Role = command.Role,
            InvitedByUserId = command.ActorUserId,
            Status = MembershipStatus.Active
        };
        _db.ClinicMemberships.Add(membership);

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            $"membership.{command.Role.ToString().ToLowerInvariant()}.invited",
            nameof(ClinicMembership),
            membership.Id);

        await _db.SaveChangesAsync(cancellationToken);

        var name = command.Name.Trim();
        return setup is { } issued
            ? new InviteReceptionistResult(
                membership.Id, user.Id, name, true, issued.Raw, StaffSetupTokens.LinkPath(issued.Raw), issued.ExpiresAt)
            : new InviteReceptionistResult(
                membership.Id, user.Id, name, SetupRequired: sharedWithOtherClinic, SetupPendingElsewhere: sharedWithOtherClinic);
    }
}

public static class StaffRoles
{
    public static void EnsureStaffRole(ClinicRole role)
    {
        if (role is not (ClinicRole.Receptionist or ClinicRole.Doctor))
        {
            throw new InvalidOperationException("Only receptionist and doctor memberships can be managed here.");
        }
    }
}

public sealed class ListReceptionistsHandler : IListReceptionistsHandler
{
    private readonly IAppDbContext _db;

    public ListReceptionistsHandler(IAppDbContext db) => _db = db;

    public async Task<IReadOnlyList<ReceptionistMembershipDto>> HandleAsync(
        Guid clinicId,
        CancellationToken cancellationToken = default,
        ClinicRole role = ClinicRole.Receptionist)
    {
        StaffRoles.EnsureStaffRole(role);
        return await _db.ClinicMemberships.AsNoTracking()
            .Where(m => m.ClinicId == clinicId && m.Role == role)
            .OrderByDescending(m => m.CreatedAt)
            .Select(m => new ReceptionistMembershipDto(
                m.Id,
                m.UserId,
                m.User!.EmailOrPhone,
                m.Status.ToString(),
                m.CreatedAt,
                m.User.PasswordHash == null && m.User.HasAppAccess))
            .Take(100)
            .ToListAsync(cancellationToken);
    }
}

public sealed class RevokeReceptionistHandler : IRevokeReceptionistHandler
{
    private readonly IAppDbContext _db;
    private readonly IPrivilegedDbContext _privileged;
    private readonly IAuditWriter _audit;

    public RevokeReceptionistHandler(IAppDbContext db, IPrivilegedDbContext privileged, IAuditWriter audit)
    {
        _db = db;
        _privileged = privileged;
        _audit = audit;
    }

    public async Task HandleAsync(
        RevokeReceptionistCommand command,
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

        if (membership.Status == MembershipStatus.Restricted)
        {
            return;
        }

        membership.Status = MembershipStatus.Restricted;

        // A revoked person who never finished setup must not be able to use their code, unless another
        // clinic still has them as active staff (completion also re-checks an active staff membership).
        var user = membership.User!;
        if (string.IsNullOrEmpty(user.PasswordHash) && user.SetupTokenHash is not null
            && !await StaffSetupTokens.HasOtherActiveStaffMembershipAsync(_privileged, user.Id, membership.Id, cancellationToken))
        {
            user.SetupTokenHash = null;
            user.SetupTokenExpiresAt = null;
        }

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            $"membership.{command.Role.ToString().ToLowerInvariant()}.revoked",
            nameof(ClinicMembership),
            membership.Id);

        await _db.SaveChangesAsync(cancellationToken);
    }
}
