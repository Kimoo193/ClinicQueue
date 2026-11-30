using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Identity;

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
