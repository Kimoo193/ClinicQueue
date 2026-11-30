using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Identity;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.IntegrationTests.Identity;

/// <summary>
/// Contract test for the routes both the reception console and the doctor console call
/// (web/src/features/reception-console/api.ts and doctor-console/api.ts). These endpoints are
/// deliberately shared, so their policy must include every role whose console actually calls
/// them — a frontend page assuming access the backend policy doesn't grant only surfaces at
/// runtime, per-role, never in a type check. Regression coverage for the ArrivalEndpoints
/// "/appointments/today" + "/call-next" and EmergencyEndpoints "/resume" fixes: both endpoints
/// were Receptionist-only (resume was Doctor-only), 403ing the other console.
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class QueueConsoleRolePolicyTests(Infrastructure.PostgresFixture fixture)
{
    private const string Password = "Password123!";

    private sealed record Seed(
        Guid ClinicId,
        Guid QueueSessionId,
        string ReceptionistEmail,
        string DoctorEmail,
        string PatientEmail);

    private AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options;
        return new AppDbContext(options);
    }

    /// <summary>One clinic, three single-role users, and an open queue session to pause/resume against.</summary>
    private async Task<Seed> SeedClinicWithEveryRoleAsync()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        db.Clinics.Add(new Domain.Identity.Clinic
        {
            Id = clinicId,
            Name = "Contract Test Clinic",
            Specialty = "OB",
            SubdomainSlug = $"contract-{Guid.NewGuid():N}"[..24],
            Timezone = "Africa/Cairo",
        });

        var passwordHash = new PasswordHasher().Hash(Password);
        var receptionist = new User { EmailOrPhone = $"recep-{Guid.NewGuid():N}@test.local", PasswordHash = passwordHash };
        var doctor = new User { EmailOrPhone = $"doc-{Guid.NewGuid():N}@test.local", PasswordHash = passwordHash };
        var patient = new User { EmailOrPhone = $"pat-{Guid.NewGuid():N}@test.local", PasswordHash = passwordHash };
        db.Users.AddRange(receptionist, doctor, patient);
        await db.SaveChangesAsync();

        db.ClinicMemberships.AddRange(
            new ClinicMembership { ClinicId = clinicId, UserId = receptionist.Id, Role = ClinicRole.Receptionist, Status = MembershipStatus.Active },
            new ClinicMembership { ClinicId = clinicId, UserId = doctor.Id, Role = ClinicRole.Doctor, Status = MembershipStatus.Active },
            new ClinicMembership { ClinicId = clinicId, UserId = patient.Id, Role = ClinicRole.Patient, Status = MembershipStatus.Active });
        await db.SaveChangesAsync();

        var session = new Domain.Queue.QueueSession
        {
            ClinicId = clinicId,
            OperatingDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = Domain.Queue.QueueSessionStatus.Open,
        };
        db.QueueSessions.Add(session);
        await db.SaveChangesAsync();

        return new Seed(clinicId, session.Id, receptionist.EmailOrPhone, doctor.EmailOrPhone, patient.EmailOrPhone);
    }

    private static HttpClient Client(Infrastructure.AppRoleApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = email, password = Password });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"valid credentials must authenticate; body={body}");
        return ExtractCookie(response, TokenService.AccessCookieName);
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

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    public static IEnumerable<object[]> ClinicStaffRoutes()
    {
        yield return [HttpMethod.Get, "/api/v1/appointments/today", null!];
        yield return [HttpMethod.Get, "/api/v1/queue-sessions/today", null!];
    }

    [Theory]
    [MemberData(nameof(ClinicStaffRoutes))]
    public async Task Receptionist_and_doctor_both_reach_shared_read_routes_patient_does_not(
        HttpMethod method, string path, object? body)
    {
        var seed = await SeedClinicWithEveryRoleAsync();
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = Client(factory);

        var receptionistToken = await LoginAsync(client, seed.ReceptionistEmail);
        var doctorToken = await LoginAsync(client, seed.DoctorEmail);
        var patientToken = await LoginAsync(client, seed.PatientEmail);

        (await SendAsync(client, method, path, receptionistToken, body)).StatusCode
            .Should().Be(HttpStatusCode.OK, $"Receptionist calls {path} from the reception console");
        (await SendAsync(client, method, path, doctorToken, body)).StatusCode
            .Should().Be(HttpStatusCode.OK, $"Doctor calls {path} from the doctor console");
        (await SendAsync(client, method, path, patientToken, body)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, $"Patient must never reach staff-only {path}");
    }

    [Fact]
    public async Task Receptionist_and_doctor_can_both_call_next_patient_can_not()
    {
        var seed = await SeedClinicWithEveryRoleAsync();
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = Client(factory);

        var receptionistToken = await LoginAsync(client, seed.ReceptionistEmail);
        var doctorToken = await LoginAsync(client, seed.DoctorEmail);
        var patientToken = await LoginAsync(client, seed.PatientEmail);

        var path = $"/api/v1/appointments/{Guid.NewGuid()}/call-next";

        // A nonexistent appointment id still proves the authorization contract: an authorized
        // role reaches the handler (404/409 from business logic), an unauthorized role never does.
        (await SendAsync(client, HttpMethod.Post, path, receptionistToken)).StatusCode
            .Should().NotBe(HttpStatusCode.Forbidden, "Receptionist pulls the next patient from the reception console");
        (await SendAsync(client, HttpMethod.Post, path, doctorToken)).StatusCode
            .Should().NotBe(HttpStatusCode.Forbidden, "the doctor console's Next button calls call-next directly");
        (await SendAsync(client, HttpMethod.Post, path, patientToken)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "Patient must never call-next");
    }

    [Fact]
    public async Task Receptionist_and_doctor_can_both_pause_and_resume_the_queue()
    {
        var seed = await SeedClinicWithEveryRoleAsync();
        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = Client(factory);

        var receptionistToken = await LoginAsync(client, seed.ReceptionistEmail);
        var doctorToken = await LoginAsync(client, seed.DoctorEmail);
        var patientToken = await LoginAsync(client, seed.PatientEmail);

        var pausePath = $"/api/v1/queue-sessions/{seed.QueueSessionId}/pause";
        var resumePath = $"/api/v1/queue-sessions/{seed.QueueSessionId}/resume";

        // Receptionist pauses (as their console does) …
        (await SendAsync(client, HttpMethod.Post, pausePath, receptionistToken, new { reason = "break" })).StatusCode
            .Should().Be(HttpStatusCode.OK, "Receptionist can pause the queue");

        // … and the Doctor console must be able to resume it — the exact bug this test guards.
        (await SendAsync(client, HttpMethod.Post, resumePath, doctorToken)).StatusCode
            .Should().Be(HttpStatusCode.OK, "Doctor must be able to resume a queue paused by reception");

        // Pause again, this time verify Receptionist can resume their own pause too.
        (await SendAsync(client, HttpMethod.Post, pausePath, doctorToken, new { reason = "doctor break" })).StatusCode
            .Should().Be(HttpStatusCode.OK, "Doctor can also pause the queue");
        (await SendAsync(client, HttpMethod.Post, resumePath, receptionistToken)).StatusCode
            .Should().Be(HttpStatusCode.OK, "Receptionist must be able to resume a queue paused by the doctor");

        // Patient never gets to touch queue control.
        (await SendAsync(client, HttpMethod.Post, pausePath, patientToken, new { reason = "n/a" })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "Patient must never pause the queue");
    }
}
