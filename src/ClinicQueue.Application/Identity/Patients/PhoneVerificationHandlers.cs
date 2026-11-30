using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Domain.Common;
using ClinicQueue.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ClinicQueue.Application.Identity.Patients;

public sealed record RequestPhoneVerificationCommand(string Phone);

public sealed record CompletePhoneVerificationCommand(string Phone, string Code, string Password, string TermsVersion);

/// <summary>SMS verification is not configured for this deployment (maps to 503).</summary>
public sealed class PhoneVerificationUnavailableException()
    : Exception("SMS verification is not available");

/// <summary>Wrong, expired, burned, consumed or unknown code — deliberately one generic outcome (maps to 400).</summary>
public sealed class InvalidPhoneVerificationException()
    : Exception(PhoneVerificationRules.InvalidCodeMessage);

public interface IRequestPhoneVerificationHandler
{
    /// <summary>Always completes the same way for known, unknown and throttled phones (no enumeration oracle).</summary>
    Task HandleAsync(RequestPhoneVerificationCommand command, CancellationToken cancellationToken = default);
}

public interface ICompletePhoneVerificationHandler
{
    Task<Guid> HandleAsync(CompletePhoneVerificationCommand command, CancellationToken cancellationToken = default);
}

/// <summary>
/// Issues a 6-digit SMS code to a reception-created (HasAppAccess=false) identity. Runs pre-auth on the
/// app role; <c>users</c> and <c>phone_verifications</c> are global tables without RLS.
/// </summary>
public sealed class RequestPhoneVerificationHandler : IRequestPhoneVerificationHandler
{
    private readonly IAppDbContext _db;
    private readonly ISmsSender _sms;
    private readonly IPhoneVerificationSettings _settings;
    private readonly ILogger<RequestPhoneVerificationHandler> _logger;

    public RequestPhoneVerificationHandler(
        IAppDbContext db,
        ISmsSender sms,
        IPhoneVerificationSettings settings,
        ILogger<RequestPhoneVerificationHandler> logger)
    {
        _db = db;
        _sms = sms;
        _settings = settings;
        _logger = logger;
    }

    public async Task HandleAsync(
        RequestPhoneVerificationCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!_settings.IsAvailable)
        {
            // Deployment-wide condition, independent of the phone: not an oracle.
            throw new PhoneVerificationUnavailableException();
        }

        var phone = OfflinePatient.NormalizePhone(command.Phone);

        var eligible = await _db.Users.AsNoTracking()
            .AnyAsync(u => u.EmailOrPhone == phone && !u.HasAppAccess, cancellationToken);
        if (!eligible)
        {
            return;
        }

        if (_db is not DbContext ef)
        {
            throw new InvalidOperationException("Phone verification requires an EF Core DbContext.");
        }

        var code = PhoneVerificationCodes.Generate();
        PhoneVerification verification;

        // Serialize per phone: concurrent requests cannot all pass the throttle and each mint a live code.
        await using (var tx = await ef.Database.BeginTransactionAsync(cancellationToken))
        {
            await PhoneVerificationLock.AcquireAsync(ef, phone, cancellationToken);

            var now = DateTime.UtcNow;
            var recent = await _db.PhoneVerifications.AsNoTracking()
                .Where(v => v.Phone == phone && v.CreatedAt > now.AddHours(-1))
                .Select(v => v.CreatedAt)
                .ToListAsync(cancellationToken);
            if (recent.Count >= PhoneVerificationRules.MaxRequestsPerHour
                || recent.Any(createdAt => createdAt > now - PhoneVerificationRules.MinRequestInterval))
            {
                return;
            }

            // Only the newest code is ever valid (the partial unique index enforces one live code per phone).
            // Superseded first, in its own statement, so the insert below can never collide with it.
            await _db.PhoneVerifications
                .Where(v => v.Phone == phone && v.ConsumedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.ConsumedAt, now), cancellationToken);

            verification = new PhoneVerification
            {
                Phone = phone,
                CodeHash = PhoneVerificationCodes.Hash(_settings.Pepper, phone, code),
                ExpiresAt = now + PhoneVerificationRules.CodeLifetime,
            };
            _db.PhoneVerifications.Add(verification);
            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        try
        {
            await _sms.SendAsync(
                phone,
                $"رمز التحقق الخاص بك في ClinicQueue: {code} (صالح لمدة 10 دقائق)\n"
                + $"Your ClinicQueue verification code: {code} (valid for 10 minutes)",
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Failing here only for real phones would reveal them; log and answer identically.
            _logger.LogError(ex, "Sending phone verification SMS failed for verification {VerificationId}.", verification.Id);
            verification.ConsumedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }
    }
}

/// <summary>
/// Verifies the code and activates the identity regardless of how many clinics it belongs to —
/// possession of the phone is the proof. Uses the BYPASSRLS context because the audit rows span the
/// identity's clinics (empty <c>app.current_clinic</c> pre-auth); every audit row is pinned to an
/// explicit ClinicId taken from that identity's own memberships, and the user + audit writes share one SaveChanges.
/// </summary>
public sealed class CompletePhoneVerificationHandler : ICompletePhoneVerificationHandler
{
    public const string AuditAction = "PatientSelfActivation";

    private readonly IPrivilegedDbContext _db;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IPhoneVerificationSettings _settings;

    public CompletePhoneVerificationHandler(
        IPrivilegedDbContext db,
        IPasswordHasher passwordHasher,
        IPhoneVerificationSettings settings)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _settings = settings;
    }

    public async Task<Guid> HandleAsync(
        CompletePhoneVerificationCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!_settings.IsAvailable)
        {
            throw new PhoneVerificationUnavailableException();
        }

        if (_db is not DbContext ef)
        {
            throw new InvalidOperationException("Phone verification requires an EF Core DbContext.");
        }

        var phone = OfflinePatient.NormalizePhone(command.Phone);
        var code = command.Code.Trim();
        var now = DateTime.UtcNow;

        await using var tx = await ef.Database.BeginTransactionAsync(cancellationToken);

        // Serialize per phone: parallel guesses each see the attempts made by the ones before them.
        await PhoneVerificationLock.AcquireAsync(ef, phone, cancellationToken);

        // Budget across ALL codes of this phone, so requesting fresh codes cannot extend guessing.
        var attemptsThisHour = await _db.PhoneVerifications
            .Where(v => v.Phone == phone && v.CreatedAt > now.AddHours(-1))
            .SumAsync(v => (int?)v.Attempts, cancellationToken) ?? 0;

        var verification = await _db.PhoneVerifications
            .Where(v => v.Phone == phone && v.ConsumedAt == null && v.ExpiresAt > now)
            .OrderByDescending(v => v.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (verification is null || attemptsThisHour >= PhoneVerificationRules.MaxAttemptsPerPhonePerHour)
        {
            throw new InvalidPhoneVerificationException();
        }

        verification.Attempts++;
        if (!PhoneVerificationCodes.Verify(_settings.Pepper, phone, code, verification.CodeHash))
        {
            if (verification.Attempts >= PhoneVerificationRules.MaxAttempts)
            {
                verification.ConsumedAt = now;
            }

            // Persist the failed attempt before answering.
            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            throw new InvalidPhoneVerificationException();
        }

        // Single-use: consumed in the same transaction as the activation below.
        verification.ConsumedAt = now;
        var user = await _db.Users.FirstOrDefaultAsync(
            u => u.EmailOrPhone == phone && !u.HasAppAccess,
            cancellationToken);
        if (user is null)
        {
            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            throw new InvalidPhoneVerificationException();
        }

        user.PasswordHash = _passwordHasher.Hash(command.Password);
        user.HasAppAccess = true;
        user.TermsAcceptedAt = now;
        user.TermsVersion = command.TermsVersion;
        user.ClaimTokenHash = null;
        user.ClaimTokenExpiresAt = null;
        user.FailedLoginAttempts = 0;
        user.LockedUntil = null;

        // One audit row in each clinic that holds this identity (that clinic's own timeline), pinned
        // explicitly because nothing else scopes a BYPASSRLS write. The user row itself carries
        // TermsAcceptedAt/TermsVersion for identities without any membership.
        var clinicIds = await _db.ClinicMemberships
            .Where(m => m.UserId == user.Id)
            .Select(m => m.ClinicId)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var clinicId in clinicIds)
        {
            _db.AuditLogs.Add(new AuditLog
            {
                ClinicId = clinicId,
                ActorUserId = user.Id,
                Action = AuditAction,
                EntityType = nameof(User),
                EntityId = user.Id,
                Timestamp = now,
                MetadataJson = "{\"method\":\"phone_otp\"}",
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return user.Id;
    }
}

/// <summary>Per-phone transaction-scoped advisory lock serializing OTP request/verify for one phone.</summary>
internal static class PhoneVerificationLock
{
    public static async Task AcquireAsync(DbContext db, string phone, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({"phone-verification:" + phone}))",
            cancellationToken);
    }
}
