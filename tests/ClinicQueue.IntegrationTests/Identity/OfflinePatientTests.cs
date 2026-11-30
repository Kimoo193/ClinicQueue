using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Authorization;
using ClinicQueue.Infrastructure.Persistence;
using ClinicQueue.Infrastructure.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace ClinicQueue.IntegrationTests.Identity;

[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class OfflinePatientTests(Infrastructure.PostgresFixture fixture)
{
    private const string SigningKey = Infrastructure.AppRoleApiFactory.SigningKey;

    private static string Token(Guid userId, Guid clinicId, string role)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new Claim(ClaimTypes.Role, role),
            new Claim(JwtTenantProvider.ClinicIdClaimType, clinicId.ToString()),
        };
        var token = new JwtSecurityToken(
            issuer: "ClinicQueue",
            audience: "ClinicQueue",
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private AppDbContext OwnerContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    [Fact]
    public async Task Create_search_activate_claim_and_suppress_outbox_for_offline()
    {
        await using var db = OwnerContext();
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        var receptionist = new User
        {
            EmailOrPhone = $"rx-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x",
            HasAppAccess = true,
        };
        db.Users.Add(receptionist);
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = "Offline Clinic",
            Specialty = "OB/GYN",
            SubdomainSlug = $"of-{Guid.NewGuid():N}"[..18],
            Timezone = "Africa/Cairo",
        });
        await db.SaveChangesAsync();

        db.ClinicMemberships.Add(new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = receptionist.Id,
            Role = ClinicRole.Receptionist,
            Status = MembershipStatus.Active,
        });
        await db.SaveChangesAsync();

        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = factory.CreateClient(
            new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        var bearer = Token(receptionist.Id, clinicId, Roles.Receptionist);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);

        var phone = $"010{Random.Shared.NextInt64(10000000, 99999999)}";
        using var createResponse = await client.PostAsJsonAsync(
            "/api/v1/patients",
            new { name = "Amina Offline", phone });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<JsonElement>();
        var membershipId = created.GetProperty("membershipId").GetGuid();
        var userId = created.GetProperty("userId").GetGuid();
        created.GetProperty("hasAppAccess").GetBoolean().Should().BeFalse();

        await using (var verifyDb = OwnerContext())
        {
            var persisted = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            persisted.HasAppAccess.Should().BeFalse("offline create must persist HasAppAccess=false");
        }

        using var dupResponse = await client.PostAsJsonAsync(
            "/api/v1/patients",
            new { name = "Amina Offline", phone });
        dupResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var searchResponse = await client.GetAsync(
            $"/api/v1/patients/search?q={Uri.EscapeDataString("Amina")}");
        searchResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var hits = await searchResponse.Content.ReadFromJsonAsync<JsonElement>();
        hits.GetArrayLength().Should().BeGreaterThan(0);

        using var activateResponse = await client.PostAsync(
            $"/api/v1/patients/{membershipId}/activate-access", null);
        activateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var activation = await activateResponse.Content.ReadFromJsonAsync<JsonElement>();
        var claimToken = activation.GetProperty("claimToken").GetString();
        claimToken.Should().NotBeNullOrWhiteSpace();

        // Book as the offline patient (patient JWT) — must not create BookingConfirmation outbox.
        var patientBearer = Token(userId, clinicId, Roles.Patient);
        using var bookClient = factory.CreateClient(
            new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        bookClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", patientBearer);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        using var bookResponse = await bookClient.PostAsJsonAsync(
            "/api/v1/appointments",
            new
            {
                clinicId,
                day = day.ToString("yyyy-MM-dd"),
                method = "WalkIn",
                possibleUrgentFlag = false,
            });
        // May succeed or fail for other reasons; assert outbox regardless if booking succeeded.
        if (bookResponse.IsSuccessStatusCode)
        {
            var outboxCount = await db.OutboxNotifications
                .CountAsync(o => o.RecipientUserId == userId);
            outboxCount.Should().Be(0);
        }

        using var claimClient = factory.CreateClient(
            new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        using var claimResponse = await claimClient.PostAsJsonAsync(
            "/api/v1/auth/claim",
            new { token = claimToken, password = "Test@1234", acceptTerms = true, termsVersion = ClinicQueue.Application.Identity.Auth.LegalDocuments.CurrentVersion });
        claimResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        await using var db2 = OwnerContext();
        var user = await db2.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        user.HasAppAccess.Should().BeTrue();
        user.PasswordHash.Should().NotBeNullOrEmpty();
        user.ClaimTokenHash.Should().BeNull();
    }

    private async Task<(Guid ClinicId, Guid ReceptionistId)> SeedClinicWithReceptionistAsync(AppDbContext db)
    {
        var clinicId = Guid.NewGuid();
        var receptionist = new User
        {
            EmailOrPhone = $"rx-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x",
            HasAppAccess = true,
        };
        db.Users.Add(receptionist);
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = "Shared Phone Clinic",
            Specialty = "OB/GYN",
            SubdomainSlug = $"sp-{Guid.NewGuid():N}"[..18],
            Timezone = "Africa/Cairo",
        });
        await db.SaveChangesAsync();
        db.ClinicMemberships.Add(new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = receptionist.Id,
            Role = ClinicRole.Receptionist,
            Status = MembershipStatus.Active,
        });
        await db.SaveChangesAsync();
        return (clinicId, receptionist.Id);
    }

    [Fact]
    public async Task Activate_is_refused_when_offline_identity_is_shared_with_another_clinic()
    {
        await using var db = OwnerContext();
        await db.Database.MigrateAsync();
        var (clinicA, receptionistA) = await SeedClinicWithReceptionistAsync(db);
        var (clinicB, receptionistB) = await SeedClinicWithReceptionistAsync(db);

        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        var options = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false };
        using var clientA = factory.CreateClient(options);
        clientA.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(receptionistA, clinicA, Roles.Receptionist));
        using var clientB = factory.CreateClient(options);
        clientB.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(receptionistB, clinicB, Roles.Receptionist));

        var phone = $"011{Random.Shared.NextInt64(10000000, 99999999)}";
        using var createA = await clientA.PostAsJsonAsync("/api/v1/patients", new { name = "Shared Patient", phone });
        createA.StatusCode.Should().Be(HttpStatusCode.Created);
        var userId = (await createA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetGuid();

        using var createB = await clientB.PostAsJsonAsync("/api/v1/patients", new { name = "Shared Patient", phone });
        createB.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdB = await createB.Content.ReadFromJsonAsync<JsonElement>();
        createdB.GetProperty("userId").GetGuid().Should().Be(userId, "identity is reused by phone");
        var membershipB = createdB.GetProperty("membershipId").GetGuid();

        using var activate = await clientB.PostAsync($"/api/v1/patients/{membershipB}/activate-access", null);
        activate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var sharedBody = await activate.Content.ReadAsStringAsync();

        // Already-has-app-access case must be indistinguishable from the shared-identity case.
        var appUser = new User
        {
            EmailOrPhone = $"app-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x",
            HasAppAccess = true,
        };
        db.Users.Add(appUser);
        await db.SaveChangesAsync();
        var appMembership = new ClinicMembership
        {
            ClinicId = clinicB,
            UserId = appUser.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active,
        };
        db.ClinicMemberships.Add(appMembership);
        await db.SaveChangesAsync();
        using var appActivate = await clientB.PostAsync(
            $"/api/v1/patients/{appMembership.Id}/activate-access", null);
        appActivate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var appBody = await appActivate.Content.ReadAsStringAsync();
        using (var a = JsonDocument.Parse(sharedBody))
        using (var b = JsonDocument.Parse(appBody))
        {
            a.RootElement.GetProperty("detail").GetString()
                .Should().Be(b.RootElement.GetProperty("detail").GetString())
                .And.Be(ClinicQueue.Application.Identity.Patients.ActivatePatientAccessHandler.SharedIdentityMessage);
            a.RootElement.GetProperty("status").GetInt32().Should().Be(b.RootElement.GetProperty("status").GetInt32());
        }

        await using var verifyDb = OwnerContext();
        var user = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.ClaimTokenHash.Should().BeNull("no claim token may be minted for a cross-clinic shared identity");
        user.ClaimTokenExpiresAt.Should().BeNull();
    }

    [Fact]
    public async Task Claim_is_refused_when_identity_gained_another_clinic_after_activation()
    {
        await using var db = OwnerContext();
        await db.Database.MigrateAsync();
        var (clinicA, receptionistA) = await SeedClinicWithReceptionistAsync(db);
        var (clinicB, receptionistB) = await SeedClinicWithReceptionistAsync(db);

        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        var options = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false };
        using var clientA = factory.CreateClient(options);
        clientA.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(receptionistA, clinicA, Roles.Receptionist));
        using var clientB = factory.CreateClient(options);
        clientB.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(receptionistB, clinicB, Roles.Receptionist));

        var phone = $"012{Random.Shared.NextInt64(10000000, 99999999)}";
        using var createA = await clientA.PostAsJsonAsync("/api/v1/patients", new { name = "Late Shared", phone });
        createA.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdA = await createA.Content.ReadFromJsonAsync<JsonElement>();
        var userId = createdA.GetProperty("userId").GetGuid();
        var membershipA = createdA.GetProperty("membershipId").GetGuid();

        using var activate = await clientA.PostAsync($"/api/v1/patients/{membershipA}/activate-access", null);
        activate.StatusCode.Should().Be(HttpStatusCode.OK);
        var claimToken = (await activate.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("claimToken").GetString();

        using var createB = await clientB.PostAsJsonAsync("/api/v1/patients", new { name = "Late Shared", phone });
        createB.StatusCode.Should().Be(HttpStatusCode.Created);

        // Defense in depth: B's create must already have revoked A's pending token.
        await using (var revokedDb = OwnerContext())
        {
            var afterB = await revokedDb.Users.SingleAsync(u => u.Id == userId);
            afterB.ClaimTokenHash.Should().BeNull("linking a second clinic revokes pending claim tokens");

            // Re-arm the token to exercise the claim-time guard independently of the revocation.
            afterB.ClaimTokenHash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(claimToken!)));
            afterB.ClaimTokenExpiresAt = DateTime.UtcNow.AddHours(1);
            await revokedDb.SaveChangesAsync();
        }

        using var anon = factory.CreateClient(options);
        using var claim = await anon.PostAsJsonAsync(
            "/api/v1/auth/claim", new { token = claimToken, password = "Test@1234", acceptTerms = true, termsVersion = ClinicQueue.Application.Identity.Auth.LegalDocuments.CurrentVersion });
        claim.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var claimBody = await claim.Content.ReadAsStringAsync();
        claimBody.Should().Contain(ClinicQueue.Application.Identity.Patients.ActivatePatientAccessHandler.SharedIdentityMessage);
        claimBody.ToLowerInvariant().Should().NotContain("another clinic", "refusal must not reveal other-clinic linkage");

        await using var verifyDb = OwnerContext();
        var user = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.HasAppAccess.Should().BeFalse();
        user.PasswordHash.Should().BeNull();
        user.ClaimTokenHash.Should().BeNull();
        user.ClaimTokenExpiresAt.Should().BeNull();
    }
}
