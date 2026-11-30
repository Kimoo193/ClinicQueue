using System.Security.Cryptography;
using System.Text;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Medical;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ClinicQueue.Application.Identity.Patients;

public sealed record OfflinePatientDto(
    Guid MembershipId,
    Guid UserId,
    string? Name,
    string Phone,
    bool HasAppAccess);

public sealed record PatientSearchResultDto(
    Guid MembershipId,
    Guid UserId,
    string? Name,
    string Phone,
    bool HasAppAccess,
    string Status);

/// <summary>Result of reception activating app access — the one-time claim code is relayed to the patient in clinic.</summary>
public sealed record ActivateAccessResult(Guid UserId, string ClaimToken, DateTime ExpiresAt);

public sealed record CreateOfflinePatientCommand(Guid ClinicId, Guid ActorUserId, string Name, string Phone);

public sealed record SearchPatientsQuery(Guid ClinicId, string Term);

public sealed record ActivatePatientAccessCommand(Guid ClinicId, Guid ActorUserId, Guid MembershipId);

public sealed record ClaimAccountCommand(string Token, string Password, string TermsVersion);

public interface ICreateOfflinePatientHandler
{
    Task<OfflinePatientDto> HandleAsync(CreateOfflinePatientCommand command, CancellationToken cancellationToken = default);
}

public interface ISearchPatientsHandler
{
    Task<IReadOnlyList<PatientSearchResultDto>> HandleAsync(SearchPatientsQuery query, CancellationToken cancellationToken = default);
}

public interface IActivatePatientAccessHandler
{
    Task<ActivateAccessResult> HandleAsync(ActivatePatientAccessCommand command, CancellationToken cancellationToken = default);
}

public interface IClaimAccountHandler
{
    Task<Guid> HandleAsync(ClaimAccountCommand command, CancellationToken cancellationToken = default);
}

internal static class OfflinePatient
{
    public static string NormalizePhone(string phone) => phone.Trim().ToLowerInvariant();

    /// <summary>SHA-256 hex — same scheme as refresh tokens, so a raw claim code is never stored.</summary>
    public static string HashToken(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    public static string NewToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}

/// <summary>
/// Reception creates a patient with name + phone only — a valid identity + medical file with no
/// login credentials (FR-120). Reuses an existing global identity for the same phone rather than
/// duplicating it, and the (ClinicId,UserId,Role) unique index enforces no-duplicate-per-clinic (FR-125).
/// </summary>
public sealed class CreateOfflinePatientHandler : ICreateOfflinePatientHandler
{
    private readonly IAppDbContext _db;
    private readonly IAuditWriter _audit;

    public CreateOfflinePatientHandler(IAppDbContext db, IAuditWriter audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<OfflinePatientDto> HandleAsync(
        CreateOfflinePatientCommand command,
        CancellationToken cancellationToken = default)
    {
        var name = command.Name.Trim();
        var phone = OfflinePatient.NormalizePhone(command.Phone);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.EmailOrPhone == phone, cancellationToken);
        if (user is not null)
        {
            var alreadyHere = await _db.ClinicMemberships.AnyAsync(
                m => m.ClinicId == command.ClinicId
                     && m.UserId == user.Id
                     && m.Role == ClinicRole.Patient,
                cancellationToken);
            if (alreadyHere)
            {
                throw new InvalidOperationException(
                    "A patient with this phone number already exists in this clinic.");
            }

            // Defense in depth: the identity is about to span another clinic, so any claim token
            // another clinic's staff already holds must stop working.
            user.ClaimTokenHash = null;
            user.ClaimTokenExpiresAt = null;
        }
        else
        {
            user = new User
            {
                EmailOrPhone = phone,
                PasswordHash = null,
                HasAppAccess = false,
                CreatedByUserId = command.ActorUserId,
            };
            _db.Users.Add(user);
        }

        var membership = new ClinicMembership
        {
            ClinicId = command.ClinicId,
            UserId = user.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active,
        };
        _db.ClinicMemberships.Add(membership);

        _db.PatientProfiles.Add(new PatientProfile
        {
            ClinicId = command.ClinicId,
            ClinicMembershipId = membership.Id,
            FullName = name,
        });

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            "OfflinePatientCreate",
            nameof(ClinicMembership),
            membership.Id,
            null);

        await _db.SaveChangesAsync(cancellationToken);

        return new OfflinePatientDto(membership.Id, user.Id, name, phone, user.HasAppAccess);
    }
}

/// <summary>Reception patient search by name or phone, scoped to the acting clinic (RLS) — FR-121.</summary>
public sealed class SearchPatientsHandler : ISearchPatientsHandler
{
    private readonly IAppDbContext _db;

    public SearchPatientsHandler(IAppDbContext db) => _db = db;

    public async Task<IReadOnlyList<PatientSearchResultDto>> HandleAsync(
        SearchPatientsQuery query,
        CancellationToken cancellationToken = default)
    {
        var term = query.Term.Trim();
        if (term.Length == 0)
        {
            return Array.Empty<PatientSearchResultDto>();
        }

        var termLower = term.ToLowerInvariant();

        var rows = await _db.ClinicMemberships.AsNoTracking()
            .Where(m => m.ClinicId == query.ClinicId && m.Role == ClinicRole.Patient)
            .Join(
                _db.Users.AsNoTracking(),
                m => m.UserId,
                u => u.Id,
                (m, u) => new { m, u })
            .GroupJoin(
                _db.PatientProfiles.AsNoTracking(),
                x => x.m.Id,
                p => p.ClinicMembershipId,
                (x, profiles) => new { x.m, x.u, profile = profiles.FirstOrDefault() })
            .Where(x =>
                x.u.EmailOrPhone.ToLower().Contains(termLower)
                || (x.profile != null && x.profile.FullName != null
                    && x.profile.FullName.ToLower().Contains(termLower)))
            .OrderBy(x => x.profile != null ? x.profile.FullName : x.u.EmailOrPhone)
            .Take(25)
            .Select(x => new PatientSearchResultDto(
                x.m.Id,
                x.u.Id,
                x.profile != null ? x.profile.FullName : null,
                x.u.EmailOrPhone,
                x.u.HasAppAccess,
                x.m.Status.ToString()))
            .ToListAsync(cancellationToken);

        return rows;
    }
}

/// <summary>
/// Reception confirms the person in clinic and mints a one-time claim code (FR-124, §2.3). App access
/// is granted only when the patient completes the claim by setting a password — not here.
/// </summary>
public sealed class ActivatePatientAccessHandler : IActivatePatientAccessHandler
{
    private static readonly TimeSpan ClaimWindow = TimeSpan.FromHours(72);

    /// <summary>
    /// Single generic refusal (409) for every case where in-clinic activation/claim must not proceed
    /// (identity already has app access, or is linked to another clinic). Deliberately identical for
    /// all causes so staff cannot use it as a cross-tenant membership oracle.
    /// </summary>
    public const string SharedIdentityMessage =
        "In-clinic activation isn't available for this patient. They can sign in or activate the account themselves.";

    private readonly IAppDbContext _db;
    private readonly IPrivilegedDbContext _privilegedDb;
    private readonly IAuditWriter _audit;

    public ActivatePatientAccessHandler(IAppDbContext db, IPrivilegedDbContext privilegedDb, IAuditWriter audit)
    {
        _db = db;
        _privilegedDb = privilegedDb;
        _audit = audit;
    }

    public async Task<ActivateAccessResult> HandleAsync(
        ActivatePatientAccessCommand command,
        CancellationToken cancellationToken = default)
    {
        var membership = await _db.ClinicMemberships
            .FirstOrDefaultAsync(
                m => m.Id == command.MembershipId
                     && m.ClinicId == command.ClinicId
                     && m.Role == ClinicRole.Patient,
                cancellationToken)
            ?? throw new InvalidOperationException("Patient membership not found.");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == membership.UserId, cancellationToken)
            ?? throw new InvalidOperationException("Patient user not found.");

        if (user.HasAppAccess)
        {
            throw new InvalidOperationException(SharedIdentityMessage);
        }

        // The offline identity is global (looked up by phone), so another clinic may share it.
        // Minting a claim token here would hand that clinic's staff a way to take over an identity
        // that also holds memberships elsewhere. ClinicMemberships is under RLS, so the app-role
        // context cannot see other clinics' rows; this existence check MUST use the BYPASSRLS
        // context. It computes a boolean only — no other-tenant data is read out or returned.
        var sharedWithOtherClinic = await _privilegedDb.ClinicMemberships.AnyAsync(
            m => m.UserId == user.Id && m.ClinicId != command.ClinicId,
            cancellationToken);
        if (sharedWithOtherClinic)
        {
            throw new InvalidOperationException(SharedIdentityMessage);
        }

        var raw = OfflinePatient.NewToken();
        var expiresAt = DateTime.UtcNow.Add(ClaimWindow);
        user.ClaimTokenHash = OfflinePatient.HashToken(raw);
        user.ClaimTokenExpiresAt = expiresAt;

        _audit.Append(
            command.ClinicId,
            command.ActorUserId,
            "OfflinePatientActivate",
            nameof(User),
            user.Id,
            null);

        await _db.SaveChangesAsync(cancellationToken);

        return new ActivateAccessResult(user.Id, raw, expiresAt);
    }
}

/// <summary>
/// Patient completes an in-clinic claim: the code proves control, a password is set, and the person
/// inherits the existing identity + full medical file (FR-124). HasAppAccess becomes true here.
/// </summary>
public sealed class ClaimAccountHandler : IClaimAccountHandler
{
    private readonly IAppDbContext _db;
    private readonly IPrivilegedDbContext _privilegedDb;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ILogger<ClaimAccountHandler> _logger;

    public ClaimAccountHandler(
        IAppDbContext db,
        IPrivilegedDbContext privilegedDb,
        IPasswordHasher passwordHasher,
        ILogger<ClaimAccountHandler> logger)
    {
        _logger = logger;
        _db = db;
        _privilegedDb = privilegedDb;
        _passwordHasher = passwordHasher;
    }

    public async Task<Guid> HandleAsync(
        ClaimAccountCommand command,
        CancellationToken cancellationToken = default)
    {
        var hash = OfflinePatient.HashToken(command.Token.Trim());
        var user = await _db.Users.FirstOrDefaultAsync(u => u.ClaimTokenHash == hash, cancellationToken)
            ?? throw new InvalidOperationException("Invalid or expired claim code.");

        if (user.ClaimTokenExpiresAt is null || user.ClaimTokenExpiresAt.Value <= DateTime.UtcNow)
        {
            throw new InvalidOperationException("Invalid or expired claim code.");
        }

        // A claim token minted while the identity belonged to one clinic must not let that clinic's
        // staff take over an identity that has since gained memberships elsewhere. Memberships are
        // under RLS, so this cross-tenant check needs the BYPASSRLS context (boolean only).
        var clinicCount = await _privilegedDb.ClinicMemberships
            .Where(m => m.UserId == user.Id)
            .Select(m => m.ClinicId)
            .Distinct()
            .CountAsync(cancellationToken);
        if (clinicCount > 1)
        {
            user.ClaimTokenHash = null;
            user.ClaimTokenExpiresAt = null;
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogWarning("Claim refused for user {UserId}: identity is linked to multiple clinics.", user.Id);
            throw new InvalidOperationException(ActivatePatientAccessHandler.SharedIdentityMessage);
        }

        user.PasswordHash = _passwordHasher.Hash(command.Password);
        user.HasAppAccess = true;
        user.TermsAcceptedAt = DateTime.UtcNow;
        user.TermsVersion = command.TermsVersion;
        user.ClaimTokenHash = null;
        user.ClaimTokenExpiresAt = null;

        await _db.SaveChangesAsync(cancellationToken);
        return user.Id;
    }
}
