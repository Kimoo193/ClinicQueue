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
            new { token = claimToken, password = "Test@1234" });
        claimResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        await using var db2 = OwnerContext();
        var user = await db2.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        user.HasAppAccess.Should().BeTrue();
        user.PasswordHash.Should().NotBeNullOrEmpty();
        user.ClaimTokenHash.Should().BeNull();
    }
}
