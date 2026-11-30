using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Application.Identity.Patients;
using ClinicQueue.Domain.Common;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicQueue.IntegrationTests.Identity;

/// <summary>
/// SMS OTP self-activation of reception-created accounts (T114). Requests run through the RLS-faithful
/// <see cref="Infrastructure.AppRoleApiFactory"/>; the SMS sender is replaced with a capturing fake so
/// codes are never read from logs.
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class PhoneVerificationTests(Infrastructure.PostgresFixture fixture)
{
    private const string Password = "Password123!";
    private const string Pepper = "integration-test-pepper-0123456789abcdef";

    private sealed class CapturingSmsSender : ISmsSender
    {
        private readonly List<(string Phone, string Message)> _sent = [];

        public IReadOnlyList<(string Phone, string Message)> Sent
        {
            get { lock (_sent) { return _sent.ToList(); } }
        }

        public string LastCode(string phone)
        {
            var message = Sent.Last(s => s.Phone == phone).Message;
            return Regex.Match(message, @"\d{6}").Value;
        }

        public Task SendAsync(string phone, string message, CancellationToken cancellationToken = default)
        {
            lock (_sent) { _sent.Add((phone, message)); }
            return Task.CompletedTask;
        }
    }

    private sealed class UnavailableSettings : IPhoneVerificationSettings
    {
        public bool IsAvailable => false;
        public string Pepper => throw new InvalidOperationException();
    }

    private AppDbContext OwnerContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    private AppDbContext BypassContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.BypassConnectionString).Options);

    private async Task<(HttpClient Client, CapturingSmsSender Sms, WebApplicationFactory<Program> Factory)> StartAsync(
        Action<IServiceCollection>? configure = null)
    {
        await using (var db = OwnerContext())
        {
            await db.Database.MigrateAsync();
        }

        var sms = new CapturingSmsSender();
        var factory = new Infrastructure.AppRoleApiFactory(fixture).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Sms:CodePepper", Pepper);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ISmsSender>(sms);
                configure?.Invoke(services);
            });
        });
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        return (client, sms, factory);
    }

    private static string NewPhone() => $"010{Random.Shared.NextInt64(10000000, 99999999)}";

    private async Task<(Guid UserId, string Phone, List<Guid> ClinicIds)> SeedOfflineIdentityAsync(int clinics)
    {
        var phone = NewPhone();
        await using var db = OwnerContext();
        var user = new User
        {
            EmailOrPhone = phone,
            HasAppAccess = false,
            ClaimTokenHash = "stale-claim-hash",
            ClaimTokenExpiresAt = DateTime.UtcNow.AddHours(1),
        };
        db.Users.Add(user);
        var clinicIds = new List<Guid>();
        for (var i = 0; i < clinics; i++)
        {
            var clinic = new Clinic
            {
                Name = $"OTP Clinic {i}",
                Specialty = "OB/GYN",
                SubdomainSlug = $"otp-{Guid.NewGuid():N}"[..18],
                Timezone = "Africa/Cairo",
            };
            db.Clinics.Add(clinic);
            clinicIds.Add(clinic.Id);
        }

        await db.SaveChangesAsync();
        foreach (var clinicId in clinicIds)
        {
            db.ClinicMemberships.Add(new ClinicMembership
            {
                ClinicId = clinicId,
                UserId = user.Id,
                Role = ClinicRole.Patient,
                Status = MembershipStatus.Active,
            });
        }

        await db.SaveChangesAsync();
        return (user.Id, phone, clinicIds);
    }

    private static Task<HttpResponseMessage> RequestCodeAsync(HttpClient client, string phone) =>
        client.PostAsJsonAsync("/api/v1/auth/phone-verification/request", new { phone });

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, string phone, string code) =>
        client.PostAsJsonAsync("/api/v1/auth/phone-verification/complete", new
        {
            phone,
            code,
            password = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });

    private static string WrongCode(string code) => code == "000000" ? "111111" : "000000";

    [Fact]
    public async Task Request_returns_identical_202_for_unknown_and_offline_phone_and_only_offline_creates_a_row()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (_, offlinePhone, _) = await SeedOfflineIdentityAsync(1);
        var unknownPhone = NewPhone();

        using var unknown = await RequestCodeAsync(client, unknownPhone);
        using var offline = await RequestCodeAsync(client, offlinePhone);

        unknown.StatusCode.Should().Be(HttpStatusCode.Accepted);
        offline.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await offline.Content.ReadAsStringAsync()).Should().Be(await unknown.Content.ReadAsStringAsync());

        await using var db = OwnerContext();
        (await db.PhoneVerifications.CountAsync(v => v.Phone == unknownPhone)).Should().Be(0);
        var row = await db.PhoneVerifications.AsNoTracking().SingleAsync(v => v.Phone == offlinePhone);
        row.CodeHash.Should().NotContain(sms.LastCode(offlinePhone), "only a keyed hash is stored");
        row.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(10), TimeSpan.FromSeconds(30));
        sms.Sent.Should().ContainSingle(s => s.Phone == offlinePhone);
        sms.Sent.Should().NotContain(s => s.Phone == unknownPhone);
    }

    [Fact]
    public async Task Request_for_account_that_already_has_app_access_creates_nothing()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var phone = NewPhone();
        await using (var db = OwnerContext())
        {
            db.Users.Add(new User { EmailOrPhone = phone, PasswordHash = "x", HasAppAccess = true });
            await db.SaveChangesAsync();
        }

        using var response = await RequestCodeAsync(client, phone);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        sms.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Complete_activates_identity_with_memberships_in_two_clinics_and_user_can_log_in()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (userId, phone, clinicIds) = await SeedOfflineIdentityAsync(2);
        (await RequestCodeAsync(client, phone)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var before = DateTime.UtcNow.AddSeconds(-1);

        using var complete = await CompleteAsync(client, phone, sms.LastCode(phone));

        complete.StatusCode.Should().Be(HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());
        await using (var db = OwnerContext())
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            user.HasAppAccess.Should().BeTrue();
            user.PasswordHash.Should().NotBeNullOrEmpty();
            user.TermsVersion.Should().Be(LegalDocuments.CurrentVersion);
            user.TermsAcceptedAt.Should().NotBeNull().And.BeOnOrAfter(before);
            user.ClaimTokenHash.Should().BeNull();
            user.ClaimTokenExpiresAt.Should().BeNull();
            (await db.PhoneVerifications.SingleAsync(v => v.Phone == phone)).ConsumedAt.Should().NotBeNull();
        }

        await using (var bypass = BypassContext())
        {
            var audits = await bypass.AuditLogs.AsNoTracking()
                .Where(a => a.EntityId == userId && a.Action == CompletePhoneVerificationHandler.AuditAction)
                .ToListAsync();
            audits.Select(a => a.ClinicId).Should().BeEquivalentTo(clinicIds);
            audits.Should().OnlyContain(a => a.ActorUserId == userId);
        }

        using var login = await client.PostAsJsonAsync(
            "/api/v1/auth/login", new { emailOrPhone = phone, password = Password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Five_wrong_codes_burn_the_code_even_for_the_correct_one()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (userId, phone, _) = await SeedOfflineIdentityAsync(1);
        await RequestCodeAsync(client, phone);
        var good = sms.LastCode(phone);

        for (var i = 0; i < PhoneVerificationRules.MaxAttempts; i++)
        {
            using var wrong = await CompleteAsync(client, phone, WrongCode(good));
            wrong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        using var afterBurn = await CompleteAsync(client, phone, good);

        afterBurn.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await afterBurn.Content.ReadAsStringAsync()).Should().Contain(PhoneVerificationRules.InvalidCodeMessage);
        await using var db = OwnerContext();
        (await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId)).HasAppAccess.Should().BeFalse();
        (await db.PhoneVerifications.SingleAsync(v => v.Phone == phone)).ConsumedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Expired_code_is_rejected()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (userId, phone, _) = await SeedOfflineIdentityAsync(1);
        await RequestCodeAsync(client, phone);
        await using (var db = OwnerContext())
        {
            await db.PhoneVerifications.Where(v => v.Phone == phone)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.ExpiresAt, DateTime.UtcNow.AddSeconds(-1)));
        }

        using var response = await CompleteAsync(client, phone, sms.LastCode(phone));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await using var verify = OwnerContext();
        (await verify.Users.AsNoTracking().SingleAsync(u => u.Id == userId)).HasAppAccess.Should().BeFalse();
    }

    [Fact]
    public async Task Consumed_code_cannot_be_reused()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (_, phone, _) = await SeedOfflineIdentityAsync(1);
        await RequestCodeAsync(client, phone);
        var code = sms.LastCode(phone);
        (await CompleteAsync(client, phone, code)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var replay = await CompleteAsync(client, phone, code);

        replay.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Second_request_within_60_seconds_does_not_create_a_new_code_and_hourly_cap_applies()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (_, phone, _) = await SeedOfflineIdentityAsync(1);

        using var first = await RequestCodeAsync(client, phone);
        using var second = await RequestCodeAsync(client, phone);

        first.StatusCode.Should().Be(HttpStatusCode.Accepted);
        second.StatusCode.Should().Be(HttpStatusCode.Accepted);
        sms.Sent.Count(s => s.Phone == phone).Should().Be(1);
        await using (var db = OwnerContext())
        {
            (await db.PhoneVerifications.CountAsync(v => v.Phone == phone)).Should().Be(1);

            // Age the row past the 60s window and pad to the hourly cap: still no new code.
            await db.PhoneVerifications.Where(v => v.Phone == phone)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.CreatedAt, DateTime.UtcNow.AddMinutes(-5)));
            for (var i = 1; i < PhoneVerificationRules.MaxRequestsPerHour; i++)
            {
                db.PhoneVerifications.Add(new PhoneVerification
                {
                    Phone = phone,
                    CodeHash = "00",
                    ExpiresAt = DateTime.UtcNow.AddMinutes(-1),
                    ConsumedAt = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync();
            await db.PhoneVerifications.Where(v => v.Phone == phone)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.CreatedAt, DateTime.UtcNow.AddMinutes(-5)));
        }

        using var capped = await RequestCodeAsync(client, phone);

        capped.StatusCode.Should().Be(HttpStatusCode.Accepted);
        sms.Sent.Count(s => s.Phone == phone).Should().Be(1);
    }

    [Fact]
    public async Task Parallel_requests_for_one_phone_leave_exactly_one_live_code()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (_, phone, _) = await SeedOfflineIdentityAsync(1);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => RequestCodeAsync(client, phone)));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Accepted);
        sms.Sent.Count(s => s.Phone == phone).Should().Be(1);
        await using var db = OwnerContext();
        (await db.PhoneVerifications.CountAsync(v => v.Phone == phone)).Should().Be(1);
        (await db.PhoneVerifications.CountAsync(v => v.Phone == phone && v.ConsumedAt == null)).Should().Be(1);
    }

    [Fact]
    public async Task Live_code_per_phone_is_unique_at_the_database_level()
    {
        var (_, phone, _) = await SeedOfflineIdentityAsync(1);
        await using var db = OwnerContext();
        db.PhoneVerifications.Add(new PhoneVerification { Phone = phone, CodeHash = "00", ExpiresAt = DateTime.UtcNow.AddMinutes(5) });
        db.PhoneVerifications.Add(new PhoneVerification { Phone = phone, CodeHash = "11", ExpiresAt = DateTime.UtcNow.AddMinutes(5) });

        var act = () => db.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Parallel_wrong_guesses_cannot_exceed_the_per_code_attempt_cap()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (_, phone, _) = await SeedOfflineIdentityAsync(1);
        await RequestCodeAsync(client, phone);
        var good = sms.LastCode(phone);

        var responses = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => CompleteAsync(client, phone, WrongCode(good))));

        // The endpoint rate limiter may answer some with 429; none may ever succeed.
        responses.Should().OnlyContain(r =>
            r.StatusCode == HttpStatusCode.BadRequest || r.StatusCode == HttpStatusCode.TooManyRequests);
        var reachedHandler = responses.Count(r => r.StatusCode == HttpStatusCode.BadRequest);
        await using var db = OwnerContext();
        var row = await db.PhoneVerifications.SingleAsync(v => v.Phone == phone);
        row.Attempts.Should().Be(Math.Min(reachedHandler, PhoneVerificationRules.MaxAttempts));
        row.Attempts.Should().BeLessThanOrEqualTo(PhoneVerificationRules.MaxAttempts);
    }

    [Fact]
    public async Task Hourly_attempt_budget_is_per_phone_across_codes()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (userId, phone, _) = await SeedOfflineIdentityAsync(1);
        await RequestCodeAsync(client, phone);
        var good = sms.LastCode(phone);
        await using (var db = OwnerContext())
        {
            // Earlier codes already burned the phone's hourly budget; the live code itself is fresh.
            db.PhoneVerifications.Add(new PhoneVerification
            {
                Phone = phone,
                CodeHash = "00",
                ExpiresAt = DateTime.UtcNow.AddMinutes(-1),
                Attempts = PhoneVerificationRules.MaxAttemptsPerPhonePerHour,
                ConsumedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using var response = await CompleteAsync(client, phone, good);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await using var check = OwnerContext();
        (await check.Users.AsNoTracking().SingleAsync(u => u.Id == userId)).HasAppAccess.Should().BeFalse();
    }

    [Fact]
    public async Task Request_after_the_60_second_window_issues_a_new_code_and_supersedes_the_old_one()
    {
        var (client, sms, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (_, phone, _) = await SeedOfflineIdentityAsync(1);
        await RequestCodeAsync(client, phone);
        var oldCode = sms.LastCode(phone);
        await using (var db = OwnerContext())
        {
            await db.PhoneVerifications.Where(v => v.Phone == phone)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.CreatedAt, DateTime.UtcNow.AddSeconds(-90)));
        }

        await RequestCodeAsync(client, phone);
        var newCode = sms.LastCode(phone);

        sms.Sent.Count(s => s.Phone == phone).Should().Be(2);
        if (oldCode != newCode)
        {
            using var oldAttempt = await CompleteAsync(client, phone, oldCode);
            oldAttempt.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        using var ok = await CompleteAsync(client, phone, newCode);
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Endpoints_return_503_when_sms_verification_is_unavailable()
    {
        var (client, _, factory) = await StartAsync(services =>
            services.AddSingleton<IPhoneVerificationSettings>(new UnavailableSettings()));
        await using var _ = factory;
        using var __ = client;

        using var request = await RequestCodeAsync(client, NewPhone());
        using var complete = await CompleteAsync(client, NewPhone(), "123456");

        request.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await request.Content.ReadAsStringAsync()).Should().Contain("SMS verification is not available");
        complete.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Register_for_a_phone_with_an_offline_record_returns_409_with_machine_readable_code()
    {
        var (client, _, factory) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var (_, phone, _) = await SeedOfflineIdentityAsync(1);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            emailOrPhone = phone,
            password = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        body.GetProperty("code").GetString().Should().Be("offline_record_exists");
    }
}
