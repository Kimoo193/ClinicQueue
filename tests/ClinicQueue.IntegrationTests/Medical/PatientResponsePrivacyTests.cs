using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Medical;
using ClinicQueue.Domain.Queue;
using ClinicQueue.Infrastructure.Authorization;
using ClinicQueue.Infrastructure.Persistence;
using ClinicQueue.Infrastructure.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace ClinicQueue.IntegrationTests.Medical;

/// <summary>
/// Release gate (FR-128, on par with tenant isolation): no patient-role API response may ever
/// contain a diagnosis, clinical note, or pinned note. Enforced server-side at the DTO boundary
/// (FR-126) — this test drives the real HTTP endpoints as a Patient and inspects the raw JSON.
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class PatientResponsePrivacyTests(Infrastructure.PostgresFixture fixture)
{
    private const string SigningKey = "integration-test-signing-key-32chars!!";

    private static readonly string[] ForbiddenKeys =
    [
        "diagnosis",
        "\"notes\"",
        "pinnednote",
        "pinned_note",
    ];

    private static string PatientToken(Guid userId, Guid clinicId)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new Claim(ClaimTypes.Role, Roles.Patient),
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

    private static void AssertNoClinicalLeak(string body)
    {
        body.Should().NotContain("ZZZ_SECRET_DIAGNOSIS");
        body.Should().NotContain("ZZZ_SECRET_CLINICAL_NOTE");
        body.Should().NotContain("ZZZ_SECRET_PINNED_NOTE");
        var lower = body.ToLowerInvariant();
        foreach (var key in ForbiddenKeys)
        {
            lower.Should().NotContain(key);
        }
    }

    [Fact]
    public async Task Patient_medical_endpoints_never_expose_diagnosis_notes_or_pinned()
    {
        await using var db = OwnerContext();
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        var patient = new User { EmailOrPhone = $"pt-{Guid.NewGuid():N}@test.local", PasswordHash = "x" };
        var doctor = new User { EmailOrPhone = $"md-{Guid.NewGuid():N}@test.local", PasswordHash = "x" };
        db.Users.AddRange(patient, doctor);
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = "Privacy Clinic",
            Specialty = "OB/GYN",
            SubdomainSlug = $"pv-{Guid.NewGuid():N}"[..18],
            Timezone = "Africa/Cairo",
        });
        await db.SaveChangesAsync();

        var membership = new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = patient.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active,
        };
        db.ClinicMemberships.Add(membership);
        var session = new QueueSession
        {
            ClinicId = clinicId,
            OperatingDate = ClinicClock.Today("Africa/Cairo"),
            Status = QueueSessionStatus.Closed,
        };
        db.QueueSessions.Add(session);
        await db.SaveChangesAsync();

        db.PatientProfiles.Add(new PatientProfile
        {
            ClinicId = clinicId,
            ClinicMembershipId = membership.Id,
            FullName = "Privacy Patient",
            BloodType = "O+",
            Allergies = "Penicillin",
            PinnedNote = "ZZZ_SECRET_PINNED_NOTE",
        });

        var appt = new Appointment
        {
            ClinicId = clinicId,
            QueueSessionId = session.Id,
            PatientMembershipId = membership.Id,
            BookedByUserId = patient.Id,
            TemporaryNumber = 1,
            RealNumber = 1,
            Status = AppointmentStatus.Completed,
        };
        db.Appointments.Add(appt);
        await db.SaveChangesAsync();

        var visit = new Visit
        {
            ClinicId = clinicId,
            AppointmentId = appt.Id,
            TreatingDoctorUserId = doctor.Id,
            Diagnosis = "ZZZ_SECRET_DIAGNOSIS",
            Notes = "ZZZ_SECRET_CLINICAL_NOTE",
        };
        db.Visits.Add(visit);
        db.Prescriptions.Add(new Prescription
        {
            ClinicId = clinicId,
            VisitId = visit.Id,
            Drug = "VisiblePill",
            Dose = "1x",
            Frequency = "daily",
            Duration = "3 days",
        });
        await db.SaveChangesAsync();

        await using var factory = new Infrastructure.AppRoleApiFactory(fixture);
        using var client = factory.CreateClient(
            new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });

        var bearer = PatientToken(patient.Id, clinicId);

        // Visit history (§3.1): date/clinic/prescriptions only.
        using (var request = new HttpRequestMessage(
                   HttpMethod.Get, $"/api/v1/patients/me/clinics/{clinicId}/visits"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("VisiblePill");
            body.Should().Contain("Privacy Clinic");
            AssertNoClinicalLeak(body);
        }

        // Self profile — allergies/meds allowed; must still never carry clinical visit fields.
        using (var request = new HttpRequestMessage(
                   HttpMethod.Get, $"/api/v1/patients/{membership.Id}/profile"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("Penicillin");
            AssertNoClinicalLeak(body);
        }
    }
}
