using ClinicQueue.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Application.Identity.Patients;

/// <summary>
/// FR-123: never create undeliverable outbox rows for reception-created (offline) patients.
/// </summary>
public static class AppAccessNotificationGate
{
    public static async Task<bool> RecipientHasAppAccessAsync(
        IAppDbContext db,
        Guid recipientUserId,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == recipientUserId)
            .Select(u => new { u.HasAppAccess })
            .FirstOrDefaultAsync(cancellationToken);

        return user is { HasAppAccess: true };
    }

    public static async Task<HashSet<Guid>> FilterRecipientsWithAppAccessAsync(
        IAppDbContext db,
        IEnumerable<Guid> recipientUserIds,
        CancellationToken cancellationToken = default)
    {
        var ids = recipientUserIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var allowed = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.HasAppAccess)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        return allowed.ToHashSet();
    }
}
