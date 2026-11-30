using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.IntegrationTests.Identity;

/// <summary>
/// Privacy Policy / Terms acceptance (T104): register and claim must carry an explicit acceptance of the
/// current document version, and the server records when and which version was accepted.
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class TermsAcceptanceTests(Infrastructure.PostgresFixture fixture)
{
    private const string Password = "Password123!";

    private AppDbContext OwnerContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    private async Task<HttpClient> CreateClientAsync(Infrastructure.AppRoleApiFactory factory)
    {
        await using var db = OwnerContext();
        await db.Database.MigrateAsync();
        return factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    public static TheoryData<object> RejectedAcceptance() => new()
    {
        new { },
        new { acceptTerms = false, termsVersion = LegalDocuments.CurrentVersion },
        new { acceptTerms = true },
        new { acceptTerms = true, termsVersion = "1999-01" },
    };

    [Theory]
    [MemberData(nameof(RejectedAcceptance))]
    public async Task Register_without_valid_acceptance_is_rejected_and_creates_nothing(object acceptance)
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var email = $"terms-{Guid.NewGuid():N}@test.local";

        using var response = await client.PostAsJsonAsync(
            "/api/v1/auth/register", Merge(new { emailOrPhone = email, password = Password }, acceptance));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await using var db = OwnerContext();
        (await db.Users.AnyAsync(u => u.EmailOrPhone == email)).Should().BeFalse();
    }

    [Fact]
    public async Task Register_with_acceptance_records_timestamp_and_version()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var email = $"terms-{Guid.NewGuid():N}@test.local";
        var before = DateTime.UtcNow.AddSeconds(-1);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            emailOrPhone = email,
            password = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        await using var db = OwnerContext();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == email);
        user.TermsVersion.Should().Be(LegalDocuments.CurrentVersion);
        user.TermsAcceptedAt.Should().NotBeNull().And.BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow.AddSeconds(1));
    }

    [Theory]
    [MemberData(nameof(RejectedAcceptance))]
    public async Task Claim_without_valid_acceptance_is_rejected_and_account_stays_unclaimed(object acceptance)
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var (userId, token) = await SeedClaimableUserAsync();

        using var response = await client.PostAsJsonAsync(
            "/api/v1/auth/claim", Merge(new { token, password = Password }, acceptance));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await using var db = OwnerContext();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.HasAppAccess.Should().BeFalse();
        user.ClaimTokenHash.Should().NotBeNull("a rejected claim must not burn the code");
        user.TermsAcceptedAt.Should().BeNull();
    }

    [Fact]
    public async Task Claim_with_acceptance_records_timestamp_and_version()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var (userId, token) = await SeedClaimableUserAsync();
        var before = DateTime.UtcNow.AddSeconds(-1);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/claim", new
        {
            token,
            password = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await using var db = OwnerContext();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.HasAppAccess.Should().BeTrue();
        user.TermsVersion.Should().Be(LegalDocuments.CurrentVersion);
        user.TermsAcceptedAt.Should().NotBeNull().And.BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow.AddSeconds(1));
    }

    private async Task<(Guid UserId, string Token)> SeedClaimableUserAsync()
    {
        var token = Guid.NewGuid().ToString("N");
        var user = new User
        {
            EmailOrPhone = $"010{Random.Shared.NextInt64(10000000, 99999999)}",
            HasAppAccess = false,
            ClaimTokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))),
            ClaimTokenExpiresAt = DateTime.UtcNow.AddHours(1),
        };
        await using var db = OwnerContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return (user.Id, token);
    }

    private static Dictionary<string, object?> Merge(object baseBody, object extra)
    {
        var merged = new Dictionary<string, object?>();
        foreach (var source in new[] { baseBody, extra })
        {
            foreach (var property in source.GetType().GetProperties())
            {
                merged[property.Name] = property.GetValue(source);
            }
        }

        return merged;
    }
}
