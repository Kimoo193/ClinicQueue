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

public sealed record InviteReceptionistResult(Guid MembershipId, Guid UserId, string Name);

public sealed record ReceptionistMembershipDto(
    Guid MembershipId,
    Guid UserId,
    string EmailOrPhone,
    string Status,
    DateTime CreatedAt);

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
    private readonly IPasswordHasher _passwordHasher;
    private readonly IAuditWriter _audit;

    public InviteReceptionistHandler(
        IAppDbContext db,
        IPasswordHasher passwordHasher,
        IAuditWriter audit)
    {
        _db = db;
        _passwordHasher = passwordHasher;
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
        if (user is null)
        {
            user = new User
            {
                EmailOrPhone = email,
                PasswordHash = _passwordHasher.Hash(Guid.NewGuid().ToString("N") + "Aa1!")
            };
            _db.Users.Add(user);
            await _db.SaveChangesAsync(cancellationToken);
        }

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

        return new InviteReceptionistResult(membership.Id, user.Id, command.Name.Trim());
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
                m.CreatedAt))
            .Take(100)
            .ToListAsync(cancellationToken);
    }
}

public sealed class RevokeReceptionistHandler : IRevokeReceptionistHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public RevokeReceptionistHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task HandleAsync(
        RevokeReceptionistCommand command,
        CancellationToken cancellationToken = default)
    {
        StaffRoles.EnsureStaffRole(command.Role);
        var membership = await _db.ClinicMemberships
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

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            $"membership.{command.Role.ToString().ToLowerInvariant()}.revoked",
            nameof(ClinicMembership),
            membership.Id);

        await _db.SaveChangesAsync(cancellationToken);
    }
}
