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
/// Redeemable staff invitation codes (T116). Staff are never matched to accounts by email/phone: the owner
/// hands a code to the right person and possession of the code is the proof. Runs through the RLS-faithful
/// <see cref="Infrastructure.AppRoleApiFactory"/> (non-owner app role).
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class StaffInvitationTests(Infrastructure.PostgresFixture fixture)
{
    private const string Password = "Password123!";

    private AppDbContext OwnerContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    private sealed record Owner(Guid ClinicId, string Token);

    private sealed record Issued(Guid InvitationId, string Code, string Link, string Role);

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
    [InlineData("receptionists", ClinicRole.Receptionist)]
    [InlineData("doctors", ClinicRole.Doctor)]
    public async Task Invite_creates_only_an_invitation_with_a_hashed_code_and_no_user_or_membership(string kind, ClinicRole role)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        await using var before = OwnerContext();
        var usersBefore = await before.Users.CountAsync();

        var issued = await InviteAsync(client, owner, kind);

        issued.Code.Length.Should().BeGreaterThanOrEqualTo(43, "256 bits base64url");
        issued.Link.Should().Be($"/join-staff?code={issued.Code}");
        issued.Role.Should().Be(role.ToString());
        await using var db = OwnerContext();
        (await db.Users.CountAsync()).Should().Be(usersBefore);
        (await db.ClinicMemberships.CountAsync(m => m.ClinicId == owner.ClinicId && m.Role == role)).Should().Be(0);
        var row = await db.StaffInvitations.AsNoTracking().SingleAsync(i => i.Id == issued.InvitationId);
        row.ClinicId.Should().Be(owner.ClinicId);
        row.CodeHash.Should().NotBe(issued.Code).And.Be(StaffInvitationCodes.Hash(issued.Code));
        row.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(72), TimeSpan.FromMinutes(2));
    }

    [Theory]
    [InlineData("receptionists", ClinicRole.Receptionist)]
    [InlineData("doctors", ClinicRole.Doctor)]
    public async Task Redeem_new_creates_account_with_terms_and_active_membership_then_code_is_spent(string kind, ClinicRole role)
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var issued = await InviteAsync(client, owner, kind);
        var email = NewEmail();

        using var redeemed = await RedeemNewAsync(client, issued.Code, email);

        redeemed.StatusCode.Should().Be(HttpStatusCode.Created, await redeemed.Content.ReadAsStringAsync());
        await using (var db = OwnerContext())
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == email);
            user.TermsVersion.Should().Be(LegalDocuments.CurrentVersion);
            user.TermsAcceptedAt.Should().NotBeNull();
            var membership = await db.ClinicMemberships.AsNoTracking().SingleAsync(m => m.UserId == user.Id);
            membership.ClinicId.Should().Be(owner.ClinicId);
            membership.Role.Should().Be(role);
            membership.Status.Should().Be(MembershipStatus.Active);
            var invitation = await db.StaffInvitations.AsNoTracking().SingleAsync(i => i.Id == issued.InvitationId);
            invitation.RedeemedAt.Should().NotBeNull();
            invitation.RedeemedByUserId.Should().Be(user.Id);
            (await db.AuditLogs.AnyAsync(a => a.ClinicId == owner.ClinicId && a.EntityId == issued.InvitationId
                                              && a.Action.EndsWith(".redeemed"))).Should().BeTrue();
        }

        using var login = await LoginRawAsync(client, email, Password);
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("termsAcceptanceRequired").GetBoolean().Should().BeFalse();

        using var again = await RedeemNewAsync(client, issued.Code, NewEmail());
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await again.Content.ReadAsStringAsync()).Should().Contain(StaffInvitationCodes.InvalidMessage);
    }

    [Fact]
    public async Task Signed_in_user_redeems_and_gets_the_membership_in_the_inviting_clinic_only()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var issued = await InviteAsync(client, owner, "receptionists");
        var (userId, token) = await RegisterPatientAsync(client);

        using var redeemed = await PostAuthed(client, token, "/api/v1/staff-invitations/redeem", new { code = issued.Code });

        redeemed.StatusCode.Should().Be(HttpStatusCode.OK, await redeemed.Content.ReadAsStringAsync());
        var body = await redeemed.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("clinicId").GetGuid().Should().Be(owner.ClinicId);
        await using (var db = OwnerContext())
        {
            (await db.ClinicMemberships.CountAsync(m => m.UserId == userId && m.ClinicId == owner.ClinicId
                                                         && m.Role == ClinicRole.Receptionist && m.Status == MembershipStatus.Active))
                .Should().Be(1);
        }

        using var switched = await PostAuthed(client, token, "/api/v1/auth/switch-clinic", new { clinicId = owner.ClinicId });
        switched.StatusCode.Should().Be(HttpStatusCode.OK);
        (await switched.Content.ReadAsStringAsync()).Should().Contain("Receptionist");

        using var second = await PostAuthed(client, token, "/api/v1/staff-invitations/redeem", new { code = issued.Code });
        second.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Redeem_requires_authentication_and_an_already_member_does_not_burn_the_code()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var first = await InviteAsync(client, owner, "receptionists");
        var second = await InviteAsync(client, owner, "receptionists");
        var (_, token) = await RegisterPatientAsync(client);

        using var anonymous = await client.PostAsJsonAsync("/api/v1/staff-invitations/redeem", new { code = first.Code });
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await PostAuthed(client, token, "/api/v1/staff-invitations/redeem", new { code = first.Code })).StatusCode
            .Should().Be(HttpStatusCode.OK);
        using var duplicate = await PostAuthed(client, token, "/api/v1/staff-invitations/redeem", new { code = second.Code });

        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        await using var db = OwnerContext();
        (await db.StaffInvitations.AsNoTracking().SingleAsync(i => i.Id == second.InvitationId)).RedeemedAt
            .Should().BeNull("a refused redemption must not consume the code");
    }

    [Fact]
    public async Task Expired_revoked_and_unknown_codes_are_rejected_with_the_same_generic_error()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var expired = await InviteAsync(client, owner, "receptionists");
        var revoked = await InviteAsync(client, owner, "receptionists");
        await using (var db = OwnerContext())
        {
            var row = await db.StaffInvitations.SingleAsync(i => i.Id == expired.InvitationId);
            row.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        using var revoke = await SendAuthed(client, HttpMethod.Delete, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/staff-invitations/{revoked.InvitationId}", null);
        revoke.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var bodies = new List<string>();
        foreach (var code in new[] { expired.Code, revoked.Code, StaffInvitationCodes.NewCode(), "x" })
        {
            using var response = await RedeemNewAsync(client, code, NewEmail());
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        bodies.Should().OnlyContain(b => b.Contains(StaffInvitationCodes.InvalidMessage));
        await using var verify = OwnerContext();
        (await verify.ClinicMemberships.CountAsync(m => m.ClinicId == owner.ClinicId && m.Role == ClinicRole.Receptionist)).Should().Be(0);
    }

    [Fact]
    public async Task Parallel_double_redeem_lets_exactly_one_succeed()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var issued = await InviteAsync(client, owner, "receptionists");

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var response = await RedeemNewAsync(client, issued.Code, NewEmail());
            return response.StatusCode;
        }));

        results.Count(s => s == HttpStatusCode.Created).Should().Be(1);
        results.Count(s => s == HttpStatusCode.BadRequest).Should().Be(3);
        await using var db = OwnerContext();
        (await db.ClinicMemberships.CountAsync(m => m.ClinicId == owner.ClinicId && m.Role == ClinicRole.Receptionist)).Should().Be(1);
    }

    [Fact]
    public async Task Redeem_new_with_an_existing_identifier_is_409_and_keeps_the_code_usable()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var issued = await InviteAsync(client, owner, "receptionists");
        var registered = NewEmail();
        var offline = $"010{Random.Shared.NextInt64(10000000, 99999999)}";
        await using (var db = OwnerContext())
        {
            db.Users.Add(new User { EmailOrPhone = registered, PasswordHash = new PasswordHasher().Hash(Password) });
            db.Users.Add(new User { EmailOrPhone = offline, HasAppAccess = false });
            await db.SaveChangesAsync();
        }

        foreach (var identifier in new[] { registered, offline })
        {
            using var conflict = await RedeemNewAsync(client, issued.Code, identifier);
            conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        using var ok = await RedeemNewAsync(client, issued.Code, NewEmail());
        ok.StatusCode.Should().Be(HttpStatusCode.Created, "the refused attempts did not consume the code");
    }

    [Fact]
    public async Task Pre_hijack_attempt_gives_the_holder_of_clinic_As_code_no_access_to_clinic_B()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var a = await CreateOwnerAsync(client);
        var b = await CreateOwnerAsync(client);
        var victimEmail = NewEmail();
        var attackerCode = await InviteAsync(client, a, "receptionists");
        var employerCode = await InviteAsync(client, b, "receptionists");

        // The real employee redeems B's code with their own account.
        (await RedeemNewAsync(client, employerCode.Code, victimEmail)).StatusCode.Should().Be(HttpStatusCode.Created);
        // A's owner cannot take that identifier over with the code A kept.
        using var takeover = await RedeemNewAsync(client, attackerCode.Code, victimEmail);
        takeover.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var attackerEmail = NewEmail();
        (await RedeemNewAsync(client, attackerCode.Code, attackerEmail)).StatusCode.Should().Be(HttpStatusCode.Created);

        await using var db = OwnerContext();
        var attacker = await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == attackerEmail);
        (await db.ClinicMemberships.AsNoTracking().Where(m => m.UserId == attacker.Id).Select(m => m.ClinicId).ToListAsync())
            .Should().BeEquivalentTo([a.ClinicId], "A's code only ever grants A's membership");
        var victim = await db.Users.AsNoTracking().SingleAsync(u => u.EmailOrPhone == victimEmail);
        (await db.ClinicMemberships.AsNoTracking().Where(m => m.UserId == victim.Id).Select(m => m.ClinicId).ToListAsync())
            .Should().BeEquivalentTo([b.ClinicId]);

        using var attackerLogin = await LoginRawAsync(client, attackerEmail, Password);
        var attackerToken = ExtractCookie(attackerLogin, TokenService.AccessCookieName);
        using var intoB = await PostAuthed(client, attackerToken, "/api/v1/auth/switch-clinic", new { clinicId = b.ClinicId });
        intoB.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Owner_of_another_clinic_cannot_list_revoke_or_reissue_invitations()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var a = await CreateOwnerAsync(client);
        var b = await CreateOwnerAsync(client);
        var issued = await InviteAsync(client, a, "doctors");

        using var list = await SendAuthed(client, HttpMethod.Get, b.Token, $"/api/v1/clinics/{a.ClinicId}/staff-invitations", null);
        using var revokeA = await SendAuthed(client, HttpMethod.Delete, b.Token, $"/api/v1/clinics/{a.ClinicId}/staff-invitations/{issued.InvitationId}", null);
        using var revokeB = await SendAuthed(client, HttpMethod.Delete, b.Token, $"/api/v1/clinics/{b.ClinicId}/staff-invitations/{issued.InvitationId}", null);
        using var reissueB = await PostAuthed(client, b.Token, $"/api/v1/clinics/{b.ClinicId}/staff-invitations/{issued.InvitationId}/reissue", null);
        using var ownList = await SendAuthed(client, HttpMethod.Get, b.Token, $"/api/v1/clinics/{b.ClinicId}/staff-invitations", null);

        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        revokeA.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        revokeB.StatusCode.Should().Be(HttpStatusCode.NotFound);
        reissueB.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownList.Content.ReadAsStringAsync()).Should().NotContain(issued.InvitationId.ToString());
        (await RedeemNewAsync(client, issued.Code, NewEmail())).StatusCode.Should().Be(HttpStatusCode.Created, "A's invitation is untouched");
    }

    [Fact]
    public async Task List_shows_pending_invitations_without_codes_and_reissue_replaces_the_old_code()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var issued = await InviteAsync(client, owner, "receptionists");

        using var list = await SendAuthed(client, HttpMethod.Get, owner.Token, $"/api/v1/clinics/{owner.ClinicId}/staff-invitations", null);
        var text = await list.Content.ReadAsStringAsync();
        text.Should().Contain(issued.InvitationId.ToString()).And.NotContain(issued.Code);

        using var reissue = await PostAuthed(client, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/staff-invitations/{issued.InvitationId}/reissue", null);
        reissue.StatusCode.Should().Be(HttpStatusCode.OK, await reissue.Content.ReadAsStringAsync());
        var newCode = (await reissue.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

        newCode.Should().NotBe(issued.Code);
        (await RedeemNewAsync(client, issued.Code, NewEmail())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RedeemNewAsync(client, newCode, NewEmail())).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Preview_returns_only_clinic_name_and_role_for_a_valid_code()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var issued = await InviteAsync(client, owner, "doctors");
        var revoked = await InviteAsync(client, owner, "doctors");
        (await SendAuthed(client, HttpMethod.Delete, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/staff-invitations/{revoked.InvitationId}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var ok = await client.GetAsync($"/api/v1/staff-invitations/preview?code={Uri.EscapeDataString(issued.Code)}");
        using var gone = await client.GetAsync($"/api/v1/staff-invitations/preview?code={Uri.EscapeDataString(revoked.Code)}");
        using var unknown = await client.GetAsync("/api/v1/staff-invitations/preview?code=nope");

        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("clinicName", "role");
        body.GetProperty("role").GetString().Should().Be("Doctor");
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Revoking_an_active_staff_membership_still_works_after_redeeming()
    {
        var (factory, client) = await StartAsync();
        await using var _ = factory;
        using var __ = client;
        var owner = await CreateOwnerAsync(client);
        var email = NewEmail();
        var issued = await InviteAsync(client, owner, "receptionists");
        (await RedeemNewAsync(client, issued.Code, email)).StatusCode.Should().Be(HttpStatusCode.Created);
        Guid membershipId;
        await using (var db = OwnerContext())
        {
            membershipId = (await db.ClinicMemberships.SingleAsync(m => m.User!.EmailOrPhone == email)).Id;
        }

        using var revoke = await SendAuthed(client, HttpMethod.Delete, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/receptionists/{membershipId}", null);

        revoke.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using var verify = OwnerContext();
        (await verify.ClinicMemberships.AsNoTracking().SingleAsync(m => m.Id == membershipId)).Status.Should().Be(MembershipStatus.Restricted);
    }

    // ---- helpers ----

    private static string NewEmail() => $"staff-{Guid.NewGuid():N}@test.local";

    private static Task<HttpResponseMessage> RedeemNewAsync(HttpClient client, string code, string identifier) =>
        client.PostAsJsonAsync("/api/v1/auth/staff-invitations/redeem-new", new
        {
            code,
            emailOrPhone = identifier,
            password = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });

    private static Task<HttpResponseMessage> LoginRawAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = email, password });

    private static async Task<Issued> InviteAsync(HttpClient client, Owner owner, string kind)
    {
        using var response = await PostAuthed(client, owner.Token,
            $"/api/v1/clinics/{owner.ClinicId}/memberships/{kind}", new { name = "Staff Member" });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new Issued(
            body.GetProperty("invitationId").GetGuid(),
            body.GetProperty("code").GetString()!,
            body.GetProperty("link").GetString()!,
            body.GetProperty("role").GetString()!);
    }

    private static async Task<Owner> CreateOwnerAsync(HttpClient client)
    {
        var email = $"owner-{Guid.NewGuid():N}@test.local";
        using var created = await client.PostAsJsonAsync("/api/v1/clinics", new
        {
            name = $"Invite {Guid.NewGuid():N}"[..20],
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
        return new Owner(clinicId, ExtractCookie(login, TokenService.AccessCookieName));
    }

    private static async Task<(Guid UserId, string Token)> RegisterPatientAsync(HttpClient client)
    {
        var email = NewEmail();
        using var register = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            emailOrPhone = email,
            password = Password,
            acceptTerms = true,
            termsVersion = LegalDocuments.CurrentVersion,
        });
        register.StatusCode.Should().Be(HttpStatusCode.Created, await register.Content.ReadAsStringAsync());
        using var login = await LoginRawAsync(client, email, Password);
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var userId = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetGuid();
        return (userId, ExtractCookie(login, TokenService.AccessCookieName));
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
