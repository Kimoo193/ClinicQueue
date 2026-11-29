using ClinicQueue.Application.Platform;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Application.Queue.Positioning;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Queue;
using ClinicQueue.Infrastructure.Auditing;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.IntegrationTests.Queue;

/// <summary>Call-next auto-completes the patient currently Inside; only one Inside at a time (T108).</summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class CallNextTests(Infrastructure.PostgresFixture fixture)
{
    private AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options;
        return new AppDbContext(options);
    }

    private static CallNextHandler CreateHandler(AppDbContext db) =>
        new(db, new ClinicAccessGate(db), new EfAuditWriter(db));

    private async Task<(Guid ClinicId, Guid SessionId, Guid A, Guid B, Guid C)> SeedAsync()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        var users = Enumerable.Range(0, 3).Select(i => new User
        {
            EmailOrPhone = $"cn-{i}-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x"
        }).ToList();
        db.Users.AddRange(users);
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = "CallNext Clinic",
            Specialty = "GP",
            SubdomainSlug = $"cn-{Guid.NewGuid():N}"[..20],
            HeadToClinicThreshold = 4
        });
        await db.SaveChangesAsync();

        var memberships = users.Select(u => new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = u.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active
        }).ToList();
        db.ClinicMemberships.AddRange(memberships);
        var session = new QueueSession
        {
            ClinicId = clinicId,
            OperatingDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = QueueSessionStatus.Open
        };
        db.QueueSessions.Add(session);
        await db.SaveChangesAsync();

        var statuses = new[] { AppointmentStatus.Inside, AppointmentStatus.Present, AppointmentStatus.Present };
        var appts = new List<Appointment>();
        for (var i = 0; i < 3; i++)
        {
            appts.Add(new Appointment
            {
                ClinicId = clinicId,
                QueueSessionId = session.Id,
                PatientMembershipId = memberships[i].Id,
                BookedByUserId = users[i].Id,
                TemporaryNumber = i + 1,
                RealNumber = i + 1,
                Status = statuses[i],
                CalledAt = i == 0 ? DateTime.UtcNow.AddMinutes(-5) : null
            });
        }

        db.Appointments.AddRange(appts);
        await db.SaveChangesAsync();
        return (clinicId, session.Id, appts[0].Id, appts[1].Id, appts[2].Id);
    }

    [Fact]
    public async Task Call_next_completes_current_inside_and_drops_count_ahead()
    {
        var seed = await SeedAsync();
        var actor = Guid.NewGuid();

        await using var db = CreateContext();
        var before = await new CountAheadService(db).ComputeForAppointmentAsync(seed.C, 4);
        before.CountAhead.Should().Be(2);

        await CreateHandler(db).HandleAsync(new CallNextCommand(seed.B, seed.ClinicId, actor));

        await using var verify = CreateContext();
        var rows = await verify.Appointments.AsNoTracking()
            .Where(a => a.ClinicId == seed.ClinicId && a.QueueSessionId == seed.SessionId)
            .ToDictionaryAsync(a => a.Id, a => a.Status);
        rows[seed.A].Should().Be(AppointmentStatus.Completed);
        rows[seed.B].Should().Be(AppointmentStatus.Inside);
        rows[seed.C].Should().Be(AppointmentStatus.Present);
        rows.Values.Count(s => s == AppointmentStatus.Inside).Should().Be(1);

        var after = await new CountAheadService(verify).ComputeForAppointmentAsync(seed.C, 4);
        after.CountAhead.Should().Be(before.CountAhead - 1);

        var audits = await verify.AuditLogs.AsNoTracking()
            .Where(a => a.ClinicId == seed.ClinicId && a.EntityId == seed.A)
            .ToListAsync();
        audits.Should().ContainSingle(a => a.Action == "AppointmentAutoCompleted" && a.ActorUserId == actor);
    }

    [Fact]
    public async Task Parallel_call_next_never_leaves_two_inside()
    {
        var seed = await SeedAsync();

        async Task CallAsync(Guid id)
        {
            await using var db = CreateContext();
            await CreateHandler(db).HandleAsync(new CallNextCommand(id, seed.ClinicId));
        }

        await Task.WhenAll(CallAsync(seed.B), CallAsync(seed.C));

        await using var verify = CreateContext();
        var statuses = await verify.Appointments.AsNoTracking()
            .Where(a => a.ClinicId == seed.ClinicId && a.QueueSessionId == seed.SessionId)
            .Select(a => a.Status)
            .ToListAsync();
        statuses.Count(s => s == AppointmentStatus.Inside).Should().Be(1);
        statuses.Count(s => s == AppointmentStatus.Completed).Should().Be(2);
    }
}
