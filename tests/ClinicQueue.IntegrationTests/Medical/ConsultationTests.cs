using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Medical;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Domain.Queue;
using ClinicQueue.Infrastructure.Auditing;
using ClinicQueue.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.IntegrationTests.Medical;

/// <summary>
/// Doctor consultation screen backend (Doctor Consultation.dc.html): context read (identity,
/// allergy, history, current draft), note + multi-line prescription upsert with replace semantics,
/// and clinical access control (FR-081, FR-082, FR-085, FR-087).
/// </summary>
[Collection(Infrastructure.PostgresCollection.Name)]
public sealed class ConsultationTests(Infrastructure.PostgresFixture fixture)
{
    private AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options;
        return new AppDbContext(options);
    }

    private async Task<(Guid ClinicId, Guid MembershipId, Guid PatientId, Guid DoctorId, Guid SessionId)>
        SeedAsync(AppDbContext db)
    {
        var clinicId = Guid.NewGuid();
        var patient = new User { EmailOrPhone = $"pt-{Guid.NewGuid():N}@test.local", PasswordHash = "x" };
        var doctor = new User { EmailOrPhone = $"md-{Guid.NewGuid():N}@test.local", PasswordHash = "x" };
        db.Users.AddRange(patient, doctor);
        db.Clinics.Add(new Clinic
        {
            Id = clinicId,
            Name = "Consult Clinic",
            Specialty = "GP",
            SubdomainSlug = $"cc-{Guid.NewGuid():N}"[..18],
            Timezone = "Africa/Cairo"
        });
        await db.SaveChangesAsync();

        var patientMem = new ClinicMembership
        {
            ClinicId = clinicId,
            UserId = patient.Id,
            Role = ClinicRole.Patient,
            Status = MembershipStatus.Active
        };
        db.ClinicMemberships.AddRange(
            patientMem,
            new ClinicMembership
            {
                ClinicId = clinicId,
                UserId = doctor.Id,
                Role = ClinicRole.Doctor,
                Status = MembershipStatus.Active
            });

        var session = new QueueSession
        {
            ClinicId = clinicId,
            OperatingDate = ClinicClock.Today("Africa/Cairo"),
            Status = QueueSessionStatus.Open
        };
        db.QueueSessions.Add(session);
        await db.SaveChangesAsync();

        return (clinicId, patientMem.Id, patient.Id, doctor.Id, session.Id);
    }

    private static Appointment NewAppointment(
        Guid clinicId, Guid sessionId, Guid membershipId, Guid patientId, int number, AppointmentStatus status) =>
        new()
        {
            ClinicId = clinicId,
            QueueSessionId = sessionId,
            PatientMembershipId = membershipId,
            BookedByUserId = patientId,
            TemporaryNumber = number,
            RealNumber = number,
            Status = status
        };

    [Fact]
    public async Task Doctor_upserts_note_and_multiple_prescriptions_then_reads_full_context()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, membershipId, patientId, doctorId, sessionId) = await SeedAsync(db);

        // Patient records their own name/DOB/allergy on the profile.
        var profile = new UpdatePatientProfileHandler(db, new EfAuditWriter(db));
        await profile.HandleAsync(new UpdatePatientProfileCommand(
            clinicId, membershipId, patientId, "Sara Ahmed", new DateOnly(1992, 3, 4),
            "O+", null, "Penicillin", null));

        // A prior completed visit becomes history.
        var past = NewAppointment(clinicId, sessionId, membershipId, patientId, 8, AppointmentStatus.Completed);
        db.Appointments.Add(past);
        await db.SaveChangesAsync();

        var upsert = new UpsertConsultationHandler(db, new EfAuditWriter(db));
        await upsert.HandleAsync(new UpsertConsultationCommand(
            clinicId, past.Id, doctorId, ClinicRole.Doctor, null, "Old visit note",
            new[] { new ConsultationPrescriptionInput("Amoxicillin", "500mg", null, "5 days") }));

        // Today's appointment, in the room.
        var current = NewAppointment(clinicId, sessionId, membershipId, patientId, 9, AppointmentStatus.Inside);
        db.Appointments.Add(current);
        await db.SaveChangesAsync();

        await upsert.HandleAsync(new UpsertConsultationCommand(
            clinicId, current.Id, doctorId, ClinicRole.Doctor, null, "Feeling better",
            new[]
            {
                new ConsultationPrescriptionInput("Paracetamol", "500mg", "TID", "5 days"),
                new ConsultationPrescriptionInput("Vitamin C", null, null, null),
            }));

        var read = new GetConsultationContextHandler(db, new EfAuditWriter(db));
        var ctx = await read.HandleAsync(new GetConsultationContextQuery(
            clinicId, current.Id, doctorId, ClinicRole.Doctor));

        ctx.FullName.Should().Be("Sara Ahmed");
        ctx.DateOfBirth.Should().Be(new DateOnly(1992, 3, 4));
        ctx.Allergies.Should().Be("Penicillin");
        ctx.Visit.Should().NotBeNull();
        ctx.Visit!.Notes.Should().Be("Feeling better");
        ctx.Visit.Prescriptions.Should().HaveCount(2);
        ctx.Visit.Prescriptions.Select(p => p.Drug).Should().Contain(new[] { "Paracetamol", "Vitamin C" });
        ctx.History.Should().ContainSingle();
        ctx.History[0].Notes.Should().Be("Old visit note");

        // Re-save with a shorter list replaces (not appends) the prescription lines.
        await upsert.HandleAsync(new UpsertConsultationCommand(
            clinicId, current.Id, doctorId, ClinicRole.Doctor, null, "Feeling better",
            new[] { new ConsultationPrescriptionInput("Paracetamol", "500mg", "TID", "5 days") }));

        var reread = await read.HandleAsync(new GetConsultationContextQuery(
            clinicId, current.Id, doctorId, ClinicRole.Doctor));
        reread.Visit!.Prescriptions.Should().ContainSingle();
        reread.Visit.Prescriptions[0].Drug.Should().Be("Paracetamol");
    }

    [Fact]
    public async Task Receptionist_cannot_read_and_owner_cannot_write_consultation()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, membershipId, patientId, doctorId, sessionId) = await SeedAsync(db);

        var appt = NewAppointment(clinicId, sessionId, membershipId, patientId, 3, AppointmentStatus.Inside);
        db.Appointments.Add(appt);
        await db.SaveChangesAsync();

        var read = new GetConsultationContextHandler(db, new EfAuditWriter(db));
        var receptionistRead = async () => await read.HandleAsync(new GetConsultationContextQuery(
            clinicId, appt.Id, doctorId, ClinicRole.Receptionist));
        await receptionistRead.Should().ThrowAsync<MedicalAccessException>();

        // ClinicOwner is read-only: cannot create a visit (only the treating Doctor may).
        var upsert = new UpsertConsultationHandler(db, new EfAuditWriter(db));
        var ownerWrite = async () => await upsert.HandleAsync(new UpsertConsultationCommand(
            clinicId, appt.Id, doctorId, ClinicRole.ClinicOwner, null, "note", Array.Empty<ConsultationPrescriptionInput>()));
        await ownerWrite.Should().ThrowAsync<MedicalAccessException>();
    }

    [Fact]
    public async Task Doctor_pinned_note_surfaces_on_every_consultation_and_survives_other_saves()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        var (clinicId, membershipId, patientId, doctorId, sessionId) = await SeedAsync(db);

        // Present (no visit yet): the pinned note is patient-level, so it can be set before any visit.
        var first = NewAppointment(clinicId, sessionId, membershipId, patientId, 1, AppointmentStatus.Present);
        var later = NewAppointment(clinicId, sessionId, membershipId, patientId, 2, AppointmentStatus.Inside);
        db.Appointments.AddRange(first, later);
        await db.SaveChangesAsync();

        var pin = new UpdatePinnedNoteHandler(db, new EfAuditWriter(db));
        var saved = await pin.HandleAsync(new UpdatePinnedNoteCommand(
            clinicId, first.Id, doctorId, ClinicRole.Doctor, "  Check thyroid every visit  "));
        saved.PinnedNote.Should().Be("Check thyroid every visit");

        // A consultation save and a patient profile edit must not wipe the doctor's note.
        await new UpsertConsultationHandler(db, new EfAuditWriter(db)).HandleAsync(new UpsertConsultationCommand(
            clinicId, later.Id, doctorId, ClinicRole.Doctor, null, "note", Array.Empty<ConsultationPrescriptionInput>()));
        await new UpdatePatientProfileHandler(db, new EfAuditWriter(db)).HandleAsync(new UpdatePatientProfileCommand(
            clinicId, membershipId, patientId, "Sara Ahmed", null, null, null, null, null));

        // Surfaces on a different appointment for the same patient.
        var read = new GetConsultationContextHandler(db, new EfAuditWriter(db));
        var ctx = await read.HandleAsync(new GetConsultationContextQuery(
            clinicId, later.Id, doctorId, ClinicRole.Doctor));
        ctx.PinnedNote.Should().Be("Check thyroid every visit");

        // Blank clears it.
        await pin.HandleAsync(new UpdatePinnedNoteCommand(clinicId, later.Id, doctorId, ClinicRole.Doctor, "   "));
        (await read.HandleAsync(new GetConsultationContextQuery(clinicId, later.Id, doctorId, ClinicRole.Doctor)))
            .PinnedNote.Should().BeNull();

        // Only the Doctor writes it: ClinicOwner and Receptionist are refused.
        foreach (var role in new[] { ClinicRole.ClinicOwner, ClinicRole.Receptionist })
        {
            var write = async () => await pin.HandleAsync(new UpdatePinnedNoteCommand(
                clinicId, later.Id, doctorId, role, "nope"));
            await write.Should().ThrowAsync<MedicalAccessException>();
        }
    }
}
