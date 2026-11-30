using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Identity;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.IntegrationTests.Identity;

/// <summary>
/// New-clinic onboarding wizard (T106) + Terms acceptance for owners and staff (T104 gap). Everything runs
/// through <see cref="Infrastructure.AppRoleApiFactory"/> (non-owner app role, RLS enforced) like production.
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class ClinicOnboardingTests(Infrastructure.PostgresFixture fixture)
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

    private sealed record CreatedClinic(Guid ClinicId, string SubdomainSlug, string? QrCodeUrl);

    private static object NewClinicBody(string email, object? acceptance = null) => Merge(
        new { name = $"Onboard {Guid.NewGuid():N}"[..20], specialty = "GP", adminEmail = email, adminPassword = Password },
        acceptance ?? new { acceptTerms = true, termsVersion = LegalDocuments.CurrentVersion });

    public static TheoryData<object> RejectedAcceptance() => new()
    {
        new { },
        new { acceptTerms = false, termsVersion = LegalDocuments.CurrentVersion },
        new { acceptTerms = true },
        new { acceptTerms = true, termsVersion = "1999-01" },
    };

    [Theory]
    [MemberData(nameof(RejectedAcceptance))]
    public async Task Create_clinic_without_valid_acceptance_is_rejected_and_creates_nothing(object acceptance)
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var email = $"owner-{Guid.NewGuid():N}@test.local";

        using var response = await client.PostAsJsonAsync("/api/v1/clinics", NewClinicBody(email, acceptance));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await using var db = OwnerContext();
        (await db.Users.AnyAsync(u => u.EmailOrPhone == email)).Should().BeFalse();
    }

    [Fact]
    public async Task Create_clinic_with_acceptance_records_terms_and_leaves_onboarding_pending()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var email = $"owner-{Guid.NewGuid():N}@test.local";
        var before = DateTime.UtcNow.AddSeconds(-1);

        var created = await CreateClinicAsync(client, email);

        await using var db = OwnerContext();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == email);
        user.TermsVersion.Should().Be(LegalDocuments.CurrentVersion);
        user.TermsAcceptedAt.Should().NotBeNull().And.BeOnOrAfter(before);
        var clinic = await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == created.ClinicId);
        clinic.OnboardingCompletedAt.Should().BeNull("setup wizard has not been completed yet");

        var login = await LoginAsync(client, email);
        login.TermsAcceptanceRequired.Should().BeFalse("the owner accepted the terms while creating the clinic");
    }

    [Fact]
    public async Task Staff_without_accepted_terms_get_a_gate_that_accept_terms_clears()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var owner = await CreateOwnerAsync(client);

        // Staff join with an invitation code and accept the Terms then. A later Terms version bump (modelled by
        // clearing the recorded acceptance) must gate them again.
        var staffEmail = $"staff-{Guid.NewGuid():N}@test.local";
        await InviteAndRedeemAsync(client, owner, "receptionists", staffEmail);
        await ClearTermsAsync(staffEmail);

        var login = await LoginAsync(client, staffEmail);
        login.TermsAcceptanceRequired.Should().BeTrue();
        var me = await GetMeAsync(client, login.Token);
        me.TermsAcceptanceRequired.Should().BeTrue();

        using var bad = await PostAuthed(client, login.Token, "/api/v1/auth/accept-terms",
            new { acceptTerms = true, termsVersion = "1999-01" });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var unchecked_ = await PostAuthed(client, login.Token, "/api/v1/auth/accept-terms",
            new { acceptTerms = false, termsVersion = LegalDocuments.CurrentVersion });
        unchecked_.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var ok = await PostAuthed(client, login.Token, "/api/v1/auth/accept-terms",
            new { acceptTerms = true, termsVersion = LegalDocuments.CurrentVersion });
        ok.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GetMeAsync(client, login.Token)).TermsAcceptanceRequired.Should().BeFalse();
        await using var db = OwnerContext();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == staffEmail);
        user.TermsVersion.Should().Be(LegalDocuments.CurrentVersion);
        user.TermsAcceptedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task A_terms_version_bump_re_gates_users_who_accepted_an_older_version()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var owner = await CreateOwnerAsync(client);

        await using (var db = OwnerContext())
        {
            var user = await db.Users.SingleAsync(u => u.EmailOrPhone == owner.Email);
            user.TermsVersion = "1999-01";
            await db.SaveChangesAsync();
        }

        (await LoginAsync(client, owner.Email)).TermsAcceptanceRequired.Should().BeTrue();
    }

    [Fact]
    public async Task Accept_terms_requires_authentication()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/accept-terms",
            new { acceptTerms = true, termsVersion = LegalDocuments.CurrentVersion });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Owner_completes_onboarding_and_edits_profile_without_touching_other_clinics()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var a = await CreateOwnerAsync(client);
        var b = await CreateOwnerAsync(client);

        // Step 1 data: profile + branding through the existing branding endpoint.
        using var patch = await SendAuthed(client, HttpMethod.Patch, a.Token, $"/api/v1/clinics/{a.ClinicId}/branding",
            new { name = "Renamed Clinic", specialty = "Cardiology", primaryColor = "#112233" });
        patch.StatusCode.Should().Be(HttpStatusCode.OK, await patch.Content.ReadAsStringAsync());

        // Another clinic's owner cannot read or write clinic A's onboarding state.
        using var crossComplete = await PostAuthed(client, b.Token, $"/api/v1/clinics/{a.ClinicId}/onboarding/complete", new { });
        crossComplete.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var crossPatch = await SendAuthed(client, HttpMethod.Patch, b.Token, $"/api/v1/clinics/{a.ClinicId}/branding",
            new { name = "Hijacked" });
        crossPatch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var crossRead = await SendAuthed(client, HttpMethod.Get, b.Token, $"/api/v1/clinics/{a.ClinicId}/settings", null);
        crossRead.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var anonymous = await client.PostAsJsonAsync($"/api/v1/clinics/{a.ClinicId}/onboarding/complete", new { });
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        await using (var db = OwnerContext())
        {
            (await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == a.ClinicId)).OnboardingCompletedAt.Should().BeNull();
        }

        using var complete = await PostAuthed(client, a.Token, $"/api/v1/clinics/{a.ClinicId}/onboarding/complete", new { });
        complete.StatusCode.Should().Be(HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());

        using var settings = await SendAuthed(client, HttpMethod.Get, a.Token, $"/api/v1/clinics/{a.ClinicId}/settings", null);
        var json = await settings.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("onboardingCompletedAt").ValueKind.Should().Be(JsonValueKind.String);

        await using var verify = OwnerContext();
        var clinicA = await verify.Clinics.AsNoTracking().SingleAsync(c => c.Id == a.ClinicId);
        clinicA.Name.Should().Be("Renamed Clinic");
        clinicA.Specialty.Should().Be("Cardiology");
        clinicA.OnboardingCompletedAt.Should().NotBeNull();
        var clinicB = await verify.Clinics.AsNoTracking().SingleAsync(c => c.Id == b.ClinicId);
        clinicB.Name.Should().NotBe("Hijacked").And.NotBe("Renamed Clinic");
        clinicB.OnboardingCompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task Owner_invites_a_doctor_into_their_own_clinic_only()
    {
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = await CreateClientAsync(factory);
        var a = await CreateOwnerAsync(client);
        var b = await CreateOwnerAsync(client);
        var doctorEmail = $"doc-{Guid.NewGuid():N}@test.local";

        var code = await InviteAsync(client, a, "doctors");
        await RedeemNewAsync(client, code, doctorEmail);

        await using (var db = OwnerContext())
        {
            var membership = await db.ClinicMemberships.AsNoTracking()
                .SingleAsync(m => m.User!.EmailOrPhone == doctorEmail);
            membership.ClinicId.Should().Be(a.ClinicId);
            membership.Role.Should().Be(ClinicRole.Doctor);
        }

        using var doctors = await SendAuthed(client, HttpMethod.Get, a.Token, $"/api/v1/clinics/{a.ClinicId}/memberships/doctors", null);
        (await doctors.Content.ReadAsStringAsync()).Should().Contain(doctorEmail);
        using var receptionists = await SendAuthed(client, HttpMethod.Get, a.Token, $"/api/v1/clinics/{a.ClinicId}/memberships/receptionists", null);
        (await receptionists.Content.ReadAsStringAsync()).Should().NotContain(doctorEmail, "doctors are listed separately");

        using var crossList = await SendAuthed(client, HttpMethod.Get, b.Token, $"/api/v1/clinics/{a.ClinicId}/memberships/doctors", null);
        crossList.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var crossInvite = await PostAuthed(client, b.Token, $"/api/v1/clinics/{a.ClinicId}/memberships/doctors", new { name = "X" });
        crossInvite.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- helpers ----

    private sealed record Owner(Guid ClinicId, string Email, string Token);

    private sealed record LoginResult(string Token, bool TermsAcceptanceRequired);

    private async Task<CreatedClinic> CreateClinicAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/clinics", NewClinicBody(email));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CreatedClinic>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;
    }

    private async Task<Owner> CreateOwnerAsync(HttpClient client)
    {
        var email = $"owner-{Guid.NewGuid():N}@test.local";
        var created = await CreateClinicAsync(client, email);
        var login = await LoginAsync(client, email);
        return new Owner(created.ClinicId, email, login.Token);
    }

    private static async Task<LoginResult> LoginAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = email, password = Password });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new LoginResult(
            ExtractCookie(response, TokenService.AccessCookieName),
            body.GetProperty("termsAcceptanceRequired").GetBoolean());
    }

    private static async Task<LoginResult> GetMeAsync(HttpClient client, string token)
    {
        using var response = await SendAuthed(client, HttpMethod.Get, token, "/api/v1/auth/me", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new LoginResult(token, body.GetProperty("termsAcceptanceRequired").GetBoolean());
    }

    /// <summary>Creates an invitation as the owner and returns the raw code.</summary>
    private static async Task<string> InviteAsync(HttpClient client, Owner owner, string kind)
    {
        using var response = await PostAuthed(client, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/{kind}", new { name = "Staff Member" });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
    }

    private static async Task RedeemNewAsync(HttpClient client, string code, string email)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/auth/staff-invitations/redeem-new", new
        {
            code,
            emailOrPhone = email,
            password = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    private async Task InviteAndRedeemAsync(HttpClient client, Owner owner, string kind, string email) =>
        await RedeemNewAsync(client, await InviteAsync(client, owner, kind), email);

    private async Task ClearTermsAsync(string email)
    {
        await using var db = OwnerContext();
        var user = await db.Users.SingleAsync(u => u.EmailOrPhone == email);
        user.TermsAcceptedAt = null;
        user.TermsVersion = null;
        await db.SaveChangesAsync();
    }

    private static Task<HttpResponseMessage> PostAuthed(HttpClient client, string token, string url, object body) =>
        SendAuthed(client, HttpMethod.Post, token, url, body);

    private static Task<HttpResponseMessage> SendAuthed(HttpClient client, HttpMethod method, string token, string url, object? body)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return client.SendAsync(request);
    }

    private static string ExtractCookie(HttpResponseMessage response, string name)
    {
        foreach (var header in response.Headers.GetValues("Set-Cookie"))
        {
            if (header.StartsWith(name + "=", StringComparison.Ordinal))
            {
                var value = header[(name.Length + 1)..];
                var end = value.IndexOf(';');
                return end >= 0 ? value[..end] : value;
            }
        }

        throw new InvalidOperationException($"Set-Cookie '{name}' not present on response.");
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
