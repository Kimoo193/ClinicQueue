using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Platform;
using ClinicQueue.Application.Queue.Booking;
using ClinicQueue.Application.Queue.Notifications;
using ClinicQueue.Application.Queue.Numbering;
using ClinicQueue.Application.Queue.Positioning;
using ClinicQueue.Application.Queue.Sessions;
using ClinicQueue.Domain.Common;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Notifications;
using ClinicQueue.Domain.Queue;
using ClinicQueue.Infrastructure.Auditing;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.IntegrationTests.Queue;

/// <summary>PriorityMode booking gates, approve/reject, and FR-116/117 (spec-addendum-01).</summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class PriorityModeTests(Infrastructure.PostgresFixture fixture)
{
    private AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options;
        return new AppDbContext(options);
    }

    private static CreateAppointmentHandler CreateBookingHandler(AppDbContext db)
    {
        var countAhead = new CountAheadService(db);
        var gate = new ClinicAccessGate(db);
        return new CreateAppointmentHandler(
            db,
            new QueueSessionService(db, gate),
            new QueueNotificationRules(db, countAhead),
            gate);
    }

    private static AssignRealNumberHandler CreateAssignHandler(AppDbContext db)
    {
        var countAhead = new CountAheadService(db);
        var gate = new ClinicAccessGate(db);
        return new AssignRealNumberHandler(
            db,
            new UrgentInjectionService(),
            new QueueNotificationRules(db, countAhead),
            gate);
    }

    private static DateOnly ClinicToday() => ClinicClock.Today("Africa/Cairo");

    private static async Task<(Guid ClinicId, User Patient, Guid MembershipId, Guid ReceptionistId)> SeedClinicAsync(
        AppDbContext db,
        PriorityMode mode)
    {
        var clinicId = Guid.NewGuid();
        var patient = new User
        {
            EmailOrPhone = $"pm-p-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x",
            HasAppAccess = true
        };
        var receptionist = new User
        {
            EmailOrPhone = $"pm-r-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x"
        };
        db.Users.AddRange(patient, receptionist);
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = $"PM {mode}",
            Specialty = "OB/GYN",
            SubdomainSlug = $"pm-{Guid.NewGuid():N}"[..20],
            UrgentRatio = 2,
            PriorityMode = mode,
            Timezone = "Africa/Cairo"
        });
        await db.SaveChangesAsync();

        var membership = new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = patient.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active
        };
        db.ClinicMemberships.Add(membership);
        db.ClinicMemberships.Add(new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = receptionist.Id,
            Role = ClinicRole.Receptionist,
            Status = MembershipStatus.Active
        });
        await db.SaveChangesAsync();
        return (clinicId, patient, membership.Id, receptionist.Id);
    }

    [Fact]
    public async Task RequestWithApproval_patient_request_sets_Pending_Type_Normal()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, patient, _, _) = await SeedClinicAsync(db, PriorityMode.RequestWithApproval);
        var book = CreateBookingHandler(db);

        var result = await book.HandleAsync(new CreateAppointmentCommand(
            clinicId, patient.Id, ClinicToday(), AppointmentMethod.WalkIn,
            PossibleUrgentFlag: true, DependentId: null));

        var appt = await db.Appointments.SingleAsync(a => a.Id == result.AppointmentId);
        appt.Type.Should().Be(AppointmentType.Normal);
        appt.UrgencyRequested.Should().BeTrue();
        appt.UrgencyStatus.Should().Be(UrgencyStatus.Pending);
        appt.PossibleUrgentFlag.Should().BeTrue();
    }

    [Fact]
    public async Task NormalOnly_rejects_patient_urgency_request()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, patient, _, _) = await SeedClinicAsync(db, PriorityMode.NormalOnly);
        var book = CreateBookingHandler(db);

        var act = async () => await book.HandleAsync(new CreateAppointmentCommand(
            clinicId, patient.Id, ClinicToday(), AppointmentMethod.WalkIn,
            PossibleUrgentFlag: true, DependentId: null));

        await act.Should().ThrowAsync<UrgencyRequestRejectedException>();
    }

    [Fact]
    public async Task ReceptionOnly_rejects_patient_urgency_request()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, patient, _, _) = await SeedClinicAsync(db, PriorityMode.ReceptionOnly);
        var book = CreateBookingHandler(db);

        var act = async () => await book.HandleAsync(new CreateAppointmentCommand(
            clinicId, patient.Id, ClinicToday(), AppointmentMethod.WalkIn,
            PossibleUrgentFlag: true, DependentId: null));

        await act.Should().ThrowAsync<UrgencyRequestRejectedException>();
    }

    [Fact]
    public async Task NormalOnly_rejects_reception_urgent_assign()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, patient, membershipId, receptionistId) = await SeedClinicAsync(
            db, PriorityMode.NormalOnly);
        var onBehalf = new OnBehalfBookingHandler(CreateBookingHandler(db), db, new EfAuditWriter(db));

        var act = async () => await onBehalf.HandleAsync(new OnBehalfBookingCommand(
            clinicId, receptionistId, membershipId, ClinicToday(),
            AppointmentType.Urgent, AppointmentMethod.WalkIn));

        await act.Should().ThrowAsync<UrgencyRequestRejectedException>();
        _ = patient;
    }

    [Fact]
    public async Task Approve_and_reject_urgency_flow()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, patient, _, receptionistId) = await SeedClinicAsync(
            db, PriorityMode.RequestWithApproval);
        var book = CreateBookingHandler(db);
        var created = await book.HandleAsync(new CreateAppointmentCommand(
            clinicId, patient.Id, ClinicToday(), AppointmentMethod.WalkIn,
            PossibleUrgentFlag: true, DependentId: null));

        var audit = new EfAuditWriter(db);
        var approve = new ApproveUrgencyHandler(db, audit);
        var approved = await approve.HandleAsync(new ApproveUrgencyCommand(
            created.AppointmentId, clinicId, receptionistId));

        approved.Type.Should().Be("Urgent");
        approved.UrgencyStatus.Should().Be("Approved");

        var appt = await db.Appointments.SingleAsync(a => a.Id == created.AppointmentId);
        appt.Type.Should().Be(AppointmentType.Urgent);
        appt.UrgencyStatus.Should().Be(UrgencyStatus.Approved);
        appt.UrgencyDecidedBy.Should().Be(receptionistId);

        var auditRows = await db.Set<AuditLog>()
            .Where(a => a.ClinicId == clinicId && a.Action == "UrgencyApprove")
            .ToListAsync();
        auditRows.Should().ContainSingle();

        var outbox = await db.OutboxNotifications
            .Where(n => n.ClinicId == clinicId && n.Type == NotificationType.UrgencyDecision)
            .ToListAsync();
        outbox.Should().ContainSingle();

        // Second patient for reject path
        var patient2 = new User
        {
            EmailOrPhone = $"pm-p2-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x",
            HasAppAccess = true
        };
        db.Users.Add(patient2);
        db.ClinicMemberships.Add(new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = patient2.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active
        });
        await db.SaveChangesAsync();

        var created2 = await book.HandleAsync(new CreateAppointmentCommand(
            clinicId, patient2.Id, ClinicToday(), AppointmentMethod.WalkIn,
            PossibleUrgentFlag: true, DependentId: null));

        var reject = new RejectUrgencyHandler(db, audit);
        var rejected = await reject.HandleAsync(new RejectUrgencyCommand(
            created2.AppointmentId, clinicId, receptionistId, "Not clinical urgency"));

        rejected.Type.Should().Be("Normal");
        rejected.UrgencyStatus.Should().Be("Rejected");

        var appt2 = await db.Appointments.SingleAsync(a => a.Id == created2.AppointmentId);
        appt2.Type.Should().Be(AppointmentType.Normal);
        appt2.UrgencyStatus.Should().Be(UrgencyStatus.Rejected);
        appt2.UrgencyRejectReason.Should().Be("Not clinical urgency");
    }

    [Fact]
    public async Task FR116_pending_urgency_does_not_participate_in_injection()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        var day = ClinicToday();
        var n1 = new User { EmailOrPhone = $"fr116-n1-{Guid.NewGuid():N}@t.local", PasswordHash = "x" };
        var n2 = new User { EmailOrPhone = $"fr116-n2-{Guid.NewGuid():N}@t.local", PasswordHash = "x" };
        var u1 = new User { EmailOrPhone = $"fr116-u1-{Guid.NewGuid():N}@t.local", PasswordHash = "x" };
        db.Users.AddRange(n1, n2, u1);
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = "FR116 Clinic",
            Specialty = "OB/GYN",
            SubdomainSlug = $"f6-{Guid.NewGuid():N}"[..20],
            UrgentRatio = 2,
            PriorityMode = PriorityMode.RequestWithApproval,
            Timezone = "Africa/Cairo"
        });
        await db.SaveChangesAsync();
        db.ClinicMemberships.AddRange(
            new ClinicMembership { ClinicId = clinicId, UserId = n1.Id, Role = ClinicRole.Patient, Status = MembershipStatus.Active },
            new ClinicMembership { ClinicId = clinicId, UserId = n2.Id, Role = ClinicRole.Patient, Status = MembershipStatus.Active },
            new ClinicMembership { ClinicId = clinicId, UserId = u1.Id, Role = ClinicRole.Patient, Status = MembershipStatus.Active });
        await db.SaveChangesAsync();

        var book = CreateBookingHandler(db);
        var a1 = await book.HandleAsync(new CreateAppointmentCommand(clinicId, n1.Id, day, AppointmentMethod.WalkIn, false, null));
        var au = await book.HandleAsync(new CreateAppointmentCommand(clinicId, u1.Id, day, AppointmentMethod.WalkIn, true, null));
        var a2 = await book.HandleAsync(new CreateAppointmentCommand(clinicId, n2.Id, day, AppointmentMethod.WalkIn, false, null));

        var pending = await db.Appointments.FirstAsync(a => a.Id == au.AppointmentId);
        pending.Type.Should().Be(AppointmentType.Normal);
        pending.UrgencyStatus.Should().Be(UrgencyStatus.Pending);

        var assign = CreateAssignHandler(db);
        var r1 = await assign.HandleAsync(new AssignRealNumberCommand(a1.AppointmentId, clinicId));
        var ru = await assign.HandleAsync(new AssignRealNumberCommand(au.AppointmentId, clinicId));
        var r2 = await assign.HandleAsync(new AssignRealNumberCommand(a2.AppointmentId, clinicId));

        r1.RealNumber.Should().Be(1);
        // Pending stays Normal → gets a real number in arrival order, no wait-for-ratio.
        ru.RealNumber.Should().Be(2);
        ru.WaitingForUrgentRatio.Should().BeFalse();
        r2.RealNumber.Should().Be(3);

        pending = await db.Appointments.AsNoTracking().FirstAsync(a => a.Id == au.AppointmentId);
        pending.Type.Should().Be(AppointmentType.Normal);
    }

    [Fact]
    public async Task FR117_mid_session_PriorityMode_change_does_not_recompute_Approved()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, patient, _, receptionistId) = await SeedClinicAsync(
            db, PriorityMode.RequestWithApproval);
        var book = CreateBookingHandler(db);
        var created = await book.HandleAsync(new CreateAppointmentCommand(
            clinicId, patient.Id, ClinicToday(), AppointmentMethod.WalkIn,
            PossibleUrgentFlag: true, DependentId: null));

        var approve = new ApproveUrgencyHandler(db, new EfAuditWriter(db));
        await approve.HandleAsync(new ApproveUrgencyCommand(
            created.AppointmentId, clinicId, receptionistId));

        var clinic = await db.Clinics.FirstAsync(c => c.Id == clinicId);
        clinic.PriorityMode = PriorityMode.NormalOnly;
        await db.SaveChangesAsync();

        var appt = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == created.AppointmentId);
        appt.Type.Should().Be(AppointmentType.Urgent);
        appt.UrgencyStatus.Should().Be(UrgencyStatus.Approved);

        // New booking under NormalOnly still rejects patient request.
        var patient2 = new User
        {
            EmailOrPhone = $"pm-fr117-{Guid.NewGuid():N}@test.local",
            PasswordHash = "x"
        };
        db.Users.Add(patient2);
        db.ClinicMemberships.Add(new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = patient2.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active
        });
        await db.SaveChangesAsync();

        var act = async () => await book.HandleAsync(new CreateAppointmentCommand(
            clinicId, patient2.Id, ClinicToday(), AppointmentMethod.WalkIn,
            PossibleUrgentFlag: true, DependentId: null));
        await act.Should().ThrowAsync<UrgencyRequestRejectedException>();
    }
}
