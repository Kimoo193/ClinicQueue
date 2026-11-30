using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicQueue.Application.Identity;
using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Identity;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.IntegrationTests.Identity;

/// <summary>
/// One-time setup code for invited staff (T116). Runs through the RLS-faithful
/// <see cref="Infrastructure.AppRoleApiFactory"/> (non-owner app role), like production.
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class StaffSetupTests(Infrastructure.PostgresFixture fixture)
{
    private const string Password = "Password123!";
    private const string NewPassword = "BrandNewPass456!";

    private AppDbContext OwnerContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    private sealed record Owner(Guid ClinicId, string Email, string Token);

    private sealed record Invite(Guid MembershipId, string Email, string? Token, bool SetupRequired, string? Link, bool PendingElsewhere);

    private async Task<(Infrastructure.AppRoleApiFactory Factory, HttpClient Client)> StartAsync()
    {
        await using (var db = OwnerContext())
        {
            await db.Database.MigrateAsync();
        }

        var factory = new Infrastructure.AppRoleApiFactory(fixture);
        return (factory, factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }));
    }

    [Theory]
    [InlineData("receptionists")]
    [InlineData("doctors")]
    public async Task Invite_new_staff_returns_code_blocks_login_and_setup_enables_it(string kind)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);

        var invite = await InviteAsync(client, owner, kind, NewEmail());

        invite.SetupRequired.Should().BeTrue();
        invite.Token.Should().NotBeNullOrEmpty();
        invite.Token!.Length.Should().BeGreaterThanOrEqualTo(43, "256 bits base64url");
        invite.Link.Should().Be($"/setup?token={invite.Token}");

        await using (var db = OwnerContext())
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == invite.Email);
            user.PasswordHash.Should().BeNull();
            user.SetupTokenHash.Should().NotBe(invite.Token, "only the hash is stored");
            user.ClaimTokenHash.Should().BeNull("staff setup does not reuse patient claim columns");
        }

        (await LoginRawAsync(client, invite.Email, Password)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var before = DateTime.UtcNow.AddSeconds(-1);
        using var setup = await SetupAsync(client, invite.Token);
        setup.StatusCode.Should().Be(HttpStatusCode.NoContent, await setup.Content.ReadAsStringAsync());

        using var login = await LoginRawAsync(client, invite.Email, NewPassword);
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("termsAcceptanceRequired").GetBoolean().Should().BeFalse();

        await using var verify = OwnerContext();
        var done = await verify.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == invite.Email);
        done.TermsVersion.Should().Be(LegalDocuments.CurrentVersion);
        done.TermsAcceptedAt.Should().BeOnOrAfter(before);
        done.SetupTokenHash.Should().BeNull();
        done.SetupTokenExpiresAt.Should().BeNull();
        (await verify.AuditLogs.AnyAsync(a =>
            a.ClinicId == owner.ClinicId && a.Action == CompleteStaffSetupHandler.AuditAction && a.EntityId == done.Id))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Reused_token_is_rejected_with_generic_error()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, "receptionists", NewEmail());

        (await SetupAsync(client, invite.Token!)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var again = await SetupAsync(client, invite.Token!, "AnotherPass789!");

        again.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await again.Content.ReadAsStringAsync()).Should().Contain(StaffSetupTokens.InvalidMessage);
        (await LoginRawAsync(client, invite.Email, NewPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Expired_unknown_and_malformed_tokens_are_rejected_identically()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, "receptionists", NewEmail());
        await using (var db = OwnerContext())
        {
            var user = await db.Users.SingleAsync(u => u.EmailOrPhone == invite.Email);
            user.SetupTokenExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var bodies = new List<string>();
        foreach (var token in new[] { invite.Token!, StaffSetupTokens.NewToken(), "x" })
        {
            using var response = await SetupAsync(client, token);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        bodies.Should().OnlyContain(b => b.Contains(StaffSetupTokens.InvalidMessage));
        (await LoginRawAsync(client, invite.Email, NewPassword)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Setup_without_terms_or_weak_password_is_rejected_and_keeps_the_code_usable()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, "receptionists", NewEmail());

        using var noTerms = await client.PostAsJsonAsync("/api/v1/auth/staff-setup",
            new { token = invite.Token, password = NewPassword, acceptTerms = false, termsVersion = LegalDocuments.CurrentVersion });
        using var weak = await SetupAsync(client, invite.Token!, "short");

        noTerms.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SetupAsync(client, invite.Token!)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Parallel_double_submit_lets_exactly_one_succeed()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, "receptionists", NewEmail());

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
        {
            using var response = await SetupAsync(client, invite.Token!, $"ParallelPass{i}word!");
            return response.StatusCode;
        }));

        results.Count(s => s == HttpStatusCode.NoContent).Should().Be(1);
        results.Count(s => s == HttpStatusCode.BadRequest).Should().Be(3);
    }

    [Theory]
    [InlineData("receptionists")]
    [InlineData("doctors")]
    public async Task Inviting_existing_user_with_password_mints_no_token_and_keeps_password(string kind)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var existingEmail = NewEmail();
        string originalHash;
        await using (var db = OwnerContext())
        {
            var user = new User { EmailOrPhone = existingEmail, PasswordHash = new PasswordHasher().Hash(Password) };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            originalHash = user.PasswordHash!;
        }

        var invite = await InviteAsync(client, owner, kind, existingEmail);

        invite.SetupRequired.Should().BeFalse();
        invite.Token.Should().BeNull();
        invite.Link.Should().BeNull();
        await using var verify = OwnerContext();
        var after = await verify.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == existingEmail);
        after.PasswordHash.Should().Be(originalHash);
        after.SetupTokenHash.Should().BeNull();
        (await LoginRawAsync(client, existingEmail, Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("receptionists")]
    [InlineData("doctors")]
    public async Task Regenerate_invalidates_old_token_and_new_one_works(string kind)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, kind, NewEmail());

        using var regenerated = await PostAuthed(client, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/{kind}/{invite.MembershipId}/setup-code", null);
        regenerated.StatusCode.Should().Be(HttpStatusCode.OK, await regenerated.Content.ReadAsStringAsync());
        var body = await regenerated.Content.ReadFromJsonAsync<JsonElement>();
        var newToken = body.GetProperty("setupToken").GetString()!;

        newToken.Should().NotBe(invite.Token);
        (await SetupAsync(client, invite.Token!)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SetupAsync(client, newToken)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var completed = await PostAuthed(client, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/{kind}/{invite.MembershipId}/setup-code", null);
        completed.StatusCode.Should().Be(HttpStatusCode.Conflict, "setup is already complete");
    }

    [Theory]
    [InlineData("receptionists")]
    [InlineData("doctors")]
    public async Task Owner_of_another_clinic_cannot_regenerate(string kind)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var a = await CreateOwnerAsync(client);
        var b = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, a, kind, NewEmail());

        using var viaWrongRoute = await PostAuthed(client, b.Token,
            $"/api/v1/clinics/{a.ClinicId}/memberships/{kind}/{invite.MembershipId}/setup-code", null);
        using var viaOwnClinic = await PostAuthed(client, b.Token,
            $"/api/v1/clinics/{b.ClinicId}/memberships/{kind}/{invite.MembershipId}/setup-code", null);

        viaWrongRoute.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        viaOwnClinic.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SetupAsync(client, invite.Token!)).StatusCode.Should().Be(HttpStatusCode.NoContent, "original code untouched");
    }

    [Theory]
    [InlineData("receptionists")]
    [InlineData("doctors")]
    public async Task Second_clinic_inviting_a_pending_identity_gets_no_code_and_cannot_regenerate(string kind)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var a = await CreateOwnerAsync(client);
        var b = await CreateOwnerAsync(client);
        var email = NewEmail();
        var first = await InviteAsync(client, a, kind, email);

        var second = await InviteAsync(client, b, kind, email);

        second.Token.Should().BeNull("B must never receive a code for an identity already staff at A");
        second.Link.Should().BeNull();
        second.SetupRequired.Should().BeTrue();
        second.PendingElsewhere.Should().BeTrue();

        using var regenerate = await PostAuthed(client, b.Token,
            $"/api/v1/clinics/{b.ClinicId}/memberships/{kind}/{second.MembershipId}/setup-code", null);
        regenerate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await regenerate.Content.ReadAsStringAsync()).Should().NotContain(a.ClinicId.ToString());

        using var regenerateByFirst = await PostAuthed(client, a.Token,
            $"/api/v1/clinics/{a.ClinicId}/memberships/{kind}/{first.MembershipId}/setup-code", null);
        regenerateByFirst.StatusCode.Should().Be(HttpStatusCode.Conflict, "the identity is now shared");

        (await SetupAsync(client, first.Token!)).StatusCode.Should().Be(HttpStatusCode.NoContent, "A's original code still works");

        using var login = await LoginRawAsync(client, email, NewPassword);
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var xToken = ExtractCookie(login, TokenService.AccessCookieName);
        using var switched = await PostAuthed(client, xToken, "/api/v1/auth/switch-clinic", new { clinicId = b.ClinicId });
        switched.StatusCode.Should().Be(HttpStatusCode.OK, await switched.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("receptionists")]
    [InlineData("doctors")]
    public async Task Revoked_before_setup_cannot_use_the_code(string kind)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, kind, NewEmail());

        using var revoked = await SendAuthed(client, HttpMethod.Delete, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/{kind}/{invite.MembershipId}", null);
        revoked.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var setup = await SetupAsync(client, invite.Token!);
        setup.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await setup.Content.ReadAsStringAsync()).Should().Contain(StaffSetupTokens.InvalidMessage);
        await using var db = OwnerContext();
        (await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == invite.Email)).PasswordHash.Should().BeNull();
    }

    [Fact]
    public async Task Code_is_rejected_when_membership_was_restricted_without_clearing_the_token()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, "receptionists", NewEmail());
        await using (var db = OwnerContext())
        {
            var membership = await db.ClinicMemberships.SingleAsync(m => m.Id == invite.MembershipId);
            membership.Status = MembershipStatus.Restricted;
            await db.SaveChangesAsync();
        }

        (await SetupAsync(client, invite.Token!)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task List_marks_staff_without_password_as_setup_pending()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var invite = await InviteAsync(client, owner, "receptionists", NewEmail());

        using var list = await SendAuthed(client, HttpMethod.Get, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/receptionists", null);

        var text = await list.Content.ReadAsStringAsync();
        var rows = JsonDocument.Parse(text).RootElement;
        var row = rows.EnumerateArray().Single(r => r.GetProperty("membershipId").GetGuid() == invite.MembershipId);
        row.GetProperty("setupPending").GetBoolean().Should().BeTrue();
        text.Should().NotContain(invite.Token!);
    }

    // ---- helpers ----

    private static string NewEmail() => $"staff-{Guid.NewGuid():N}@test.local";

    private static Task<HttpResponseMessage> SetupAsync(HttpClient client, string token, string? password = null) =>
        client.PostAsJsonAsync("/api/v1/auth/staff-setup", new
        {
            token,
            password = password ?? NewPassword,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });

    private static Task<HttpResponseMessage> LoginRawAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = email, password });

    private static async Task<Invite> InviteAsync(HttpClient client, Owner owner, string kind, string email)
    {
        using var response = await PostAuthed(client, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/{kind}", new { email, name = "Staff Member" });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new Invite(
            body.GetProperty("membershipId").GetGuid(),
            email,
            body.GetProperty("setupToken").GetString(),
            body.GetProperty("setupRequired").GetBoolean(),
            body.GetProperty("setupLink").GetString(),
            body.GetProperty("setupPendingElsewhere").GetBoolean());
    }

    private static async Task<Owner> CreateOwnerAsync(HttpClient client)
    {
        var email = $"owner-{Guid.NewGuid():N}@test.local";
        using var created = await client.PostAsJsonAsync("/api/v1/clinics", new
        {
            name = $"Setup {Guid.NewGuid():N}"[..20],
            specialty = "GP",
            adminEmail = email,
            adminPassword = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var clinicId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clinicId").GetGuid();

        using var login = await LoginRawAsync(client, email, Password);
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        return new Owner(clinicId, email, ExtractCookie(login, TokenService.AccessCookieName));
    }

    private static Task<HttpResponseMessage> PostAuthed(HttpClient client, string token, string url, object? body) =>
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
}
