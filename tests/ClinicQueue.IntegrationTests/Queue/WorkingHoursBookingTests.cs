using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ClinicQueue.Domain.Common;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Authorization;
using ClinicQueue.Infrastructure.Persistence;
using ClinicQueue.Infrastructure.Tenancy;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace ClinicQueue.IntegrationTests.Queue;

/// <summary>
/// T118: patient bookings honour the clinic's working hours (clinic timezone); reception can
/// always book on behalf (audited with outsideWorkingHours). Request path runs as the app role.
/// Time is controlled with a <see cref="TimeProvider"/>: Africa/Cairo is UTC+2 in January 2030.
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class WorkingHoursBookingTests(Infrastructure.PostgresFixture fixture)
{
    // 2030-01-05 is a Saturday (closed in OpenSunMon); 2030-01-06 a Sunday.
    private const string OpenSunMon =
        """{"version":1,"days":{"sun":{"open":"09:00","close":"17:00"},"mon":{"open":"09:00","close":"17:00"}}}""";

    private static readonly DateTimeOffset SaturdayNoonCairo = new(2030, 1, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SundayBeforeOpenCairo = new(2030, 1, 6, 5, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SundayNoonCairo = new(2030, 1, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SundayEveningCairo = new(2030, 1, 6, 16, 0, 0, TimeSpan.Zero);

    private sealed record Seed(Guid ClinicId, Guid PatientUserId, Guid PatientMembershipId, Guid ReceptionistId);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private AppDbContext OwnerContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    private async Task<Seed> SeedAsync(string? workingHoursJson)
    {
        await using var db = OwnerContext();
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = "Hours Clinic",
            Specialty = "OB/GYN",
            SubdomainSlug = $"wh-{Guid.NewGuid():N}"[..18],
            Timezone = "Africa/Cairo",
            WorkingHoursJson = workingHoursJson,
        });
        var patient = new User { EmailOrPhone = $"wh-p-{Guid.NewGuid():N}@test.local", PasswordHash = "x" };
        var receptionist = new User { EmailOrPhone = $"wh-r-{Guid.NewGuid():N}@test.local", PasswordHash = "x" };
        db.Users.AddRange(patient, receptionist);
        await db.SaveChangesAsync();

        var patientMembership = new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = patient.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active,
        };
        db.ClinicMemberships.AddRange(
            patientMembership,
            new ClinicMembership
            {
                ClinicId = clinicId,
                UserId = receptionist.Id,
                Role = ClinicRole.Receptionist,
                Status = MembershipStatus.Active,
            });
        await db.SaveChangesAsync();

        return new Seed(clinicId, patient.Id, patientMembership.Id, receptionist.Id);
    }

    private HttpClient ClientAt(
        Infrastructure.AppRoleApiFactory factory, DateTimeOffset now, Guid userId, Guid clinicId, string role)
    {
        var client = factory
            .WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(new FixedTimeProvider(now))))
            .CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(userId, clinicId, role));
        return client;
    }

    private static string Token(Guid userId, Guid clinicId, string role)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Infrastructure.AppRoleApiFactory.SigningKey));
        var token = new JwtSecurityToken(
            issuer: "ClinicQueue",
            audience: "ClinicQueue",
            claims:
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new Claim(ClaimTypes.Role, role),
                new Claim(JwtTenantProvider.ClinicIdClaimType, clinicId.ToString()),
            ],
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string LocalDay(DateTimeOffset utc) => utc.AddHours(2).ToString("yyyy-MM-dd");

    private static Task<HttpResponseMessage> PatientBookAsync(HttpClient client, Seed seed, DateTimeOffset now) =>
        client.PostAsJsonAsync("/api/v1/appointments", new
        {
            clinicId = seed.ClinicId,
            day = LocalDay(now),
            method = "WalkIn",
            possibleUrgentFlag = false,
        });

    private static async Task AssertClosedAsync(HttpResponseMessage response, string code)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().Should().Be(code);
    }

    private async Task AssertNoSessionOpenedAsync(Guid clinicId)
    {
        await using var db = OwnerContext();
        (await db.QueueSessions.CountAsync(s => s.ClinicId == clinicId)).Should().Be(0);
        (await db.Appointments.CountAsync(a => a.ClinicId == clinicId)).Should().Be(0);
    }

    [Fact]
    public async Task Patient_booking_on_a_closed_day_is_rejected_and_opens_no_session()
    {
        var seed = await SeedAsync(OpenSunMon);
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = ClientAt(factory, SaturdayNoonCairo, seed.PatientUserId, seed.ClinicId, Roles.Patient);

        using var response = await PatientBookAsync(client, seed, SaturdayNoonCairo);

        await AssertClosedAsync(response, "clinic_closed");
        await AssertNoSessionOpenedAsync(seed.ClinicId);
    }

    [Fact]
    public async Task Patient_booking_after_closing_time_today_is_rejected_and_opens_no_session()
    {
        var seed = await SeedAsync(OpenSunMon);
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = ClientAt(factory, SundayEveningCairo, seed.PatientUserId, seed.ClinicId, Roles.Patient);

        using var response = await PatientBookAsync(client, seed, SundayEveningCairo);

        await AssertClosedAsync(response, "clinic_closed_now");
        await AssertNoSessionOpenedAsync(seed.ClinicId);
    }

    [Theory]
    [InlineData("within")]
    [InlineData("before-opening")]
    public async Task Patient_booking_on_an_open_day_before_closing_succeeds(string moment)
    {
        var now = moment == "within" ? SundayNoonCairo : SundayBeforeOpenCairo;
        var seed = await SeedAsync(OpenSunMon);
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = ClientAt(factory, now, seed.PatientUserId, seed.ClinicId, Roles.Patient);

        using var response = await PatientBookAsync(client, seed, now);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    public async Task Clinic_without_usable_hours_accepts_bookings_any_time(string? json)
    {
        var seed = await SeedAsync(json);
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = ClientAt(factory, SaturdayNoonCairo, seed.PatientUserId, seed.ClinicId, Roles.Patient);

        using var response = await PatientBookAsync(client, seed, SaturdayNoonCairo);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Reception_on_behalf_booking_on_a_closed_day_is_allowed_and_audited_as_outside_hours()
    {
        var seed = await SeedAsync(OpenSunMon);
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = ClientAt(factory, SaturdayNoonCairo, seed.ReceptionistId, seed.ClinicId, Roles.Receptionist);

        using var response = await client.PostAsJsonAsync("/api/v1/appointments/on-behalf", new
        {
            clinicId = seed.ClinicId,
            patientRef = seed.PatientMembershipId,
            day = LocalDay(SaturdayNoonCairo),
            type = "Normal",
            method = "WalkIn",
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var appointmentId = body.GetProperty("appointmentId").GetGuid();

        await using var db = OwnerContext();
        var audit = await db.Set<AuditLog>().SingleAsync(a =>
            a.ClinicId == seed.ClinicId && a.Action == "OnBehalfBooking" && a.EntityId == appointmentId);
        audit.ActorUserId.Should().Be(seed.ReceptionistId);
        using var metadata = JsonDocument.Parse(audit.MetadataJson!);
        metadata.RootElement.GetProperty("outsideWorkingHours").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Reception_on_behalf_booking_within_hours_is_audited_as_inside_hours()
    {
        var seed = await SeedAsync(OpenSunMon);
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = ClientAt(factory, SundayNoonCairo, seed.ReceptionistId, seed.ClinicId, Roles.Receptionist);

        using var response = await client.PostAsJsonAsync("/api/v1/appointments/on-behalf", new
        {
            clinicId = seed.ClinicId,
            patientRef = seed.PatientMembershipId,
            day = LocalDay(SundayNoonCairo),
            type = "Normal",
            method = "WalkIn",
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        await using var db = OwnerContext();
        var audit = await db.Set<AuditLog>().SingleAsync(a =>
            a.ClinicId == seed.ClinicId && a.Action == "OnBehalfBooking");
        using var metadata = JsonDocument.Parse(audit.MetadataJson!);
        metadata.RootElement.GetProperty("outsideWorkingHours").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Booking_policy_exposes_normalized_working_hours_or_null()
    {
        var configured = await SeedAsync(OpenSunMon);
        var unset = await SeedAsync(null);
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);

        using var configuredClient = ClientAt(
            factory, SundayNoonCairo, configured.PatientUserId, configured.ClinicId, Roles.Patient);
        var hours = await configuredClient.GetFromJsonAsync<JsonElement>(
            $"/api/v1/clinics/{configured.ClinicId}/booking-policy");
        hours.GetProperty("timezone").GetString().Should().Be("Africa/Cairo");
        var days = hours.GetProperty("workingHours");
        days.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sun", "mon");
        days.GetProperty("sun").GetProperty("open").GetString().Should().Be("09:00");
        days.GetProperty("sun").GetProperty("close").GetString().Should().Be("17:00");

        using var unsetClient = ClientAt(factory, SundayNoonCairo, unset.PatientUserId, unset.ClinicId, Roles.Patient);
        var none = await unsetClient.GetFromJsonAsync<JsonElement>(
            $"/api/v1/clinics/{unset.ClinicId}/booking-policy");
        none.GetProperty("workingHours").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
