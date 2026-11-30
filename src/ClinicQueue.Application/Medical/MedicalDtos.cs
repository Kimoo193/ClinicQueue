using FluentValidation;

namespace ClinicQueue.Application.Medical;

public sealed record CreateVisitRequest(string Diagnosis, string Notes);

public sealed record UpdateVisitRequest(string Diagnosis, string Notes);

public sealed record VisitResponse(
    Guid VisitId,
    Guid AppointmentId,
    Guid TreatingDoctorUserId,
    string Diagnosis,
    string Notes,
    IReadOnlyList<PrescriptionResponse> Prescriptions);

public sealed record IssuePrescriptionRequest(
    string Drug,
    string Dose,
    string Frequency,
    string Duration);

public sealed record PrescriptionResponse(
    Guid PrescriptionId,
    string Drug,
    string Dose,
    string Frequency,
    string Duration);

public sealed record PatientProfileResponse(
    Guid MembershipId,
    string? FullName,
    DateOnly? DateOfBirth,
    string? BloodType,
    string? ChronicConditions,
    string? Allergies,
    string? CurrentMedications);

public sealed record UpdatePatientProfileRequest(
    string? FullName,
    DateOnly? DateOfBirth,
    string? BloodType,
    string? ChronicConditions,
    string? Allergies,
    string? CurrentMedications);

/// <summary>
/// Patient-facing visit record. Deliberately excludes Diagnosis and clinical Notes — the doctor's
/// clinical detail is never disclosed to patients (FR-126/127). Only dates + prescriptions the doctor
/// chose to record are visible (§3.1). This exclusion is enforced here at the DTO boundary, not in the UI.
/// </summary>
public sealed record PatientVisitDto(
    Guid VisitId,
    DateTime Date,
    string ClinicName,
    IReadOnlyList<PrescriptionResponse> Prescriptions);

// ---- Doctor consultation screen (Doctor Consultation.dc.html) ----

/// <summary>A single line the doctor adds to the prescription list — free-form drug + optional detail.</summary>
public sealed record ConsultationPrescriptionInput(
    string Drug,
    string? Dose,
    string? Frequency,
    string? Duration);

/// <summary>Upsert the note + full prescription list for an appointment's visit in one call.</summary>
public sealed record UpsertConsultationRequest(
    string? Diagnosis,
    string? Notes,
    IReadOnlyList<ConsultationPrescriptionInput>? Prescriptions);

public sealed record ConsultationVisitDto(
    Guid VisitId,
    DateTime Date,
    string Diagnosis,
    string Notes,
    IReadOnlyList<PrescriptionResponse> Prescriptions);

/// <summary>Everything the consultation screen needs about the patient in front of the doctor.</summary>
public sealed record ConsultationContextDto(
    Guid AppointmentId,
    int TemporaryNumber,
    int? RealNumber,
    string Type,
    string Status,
    string? PatientLabel,
    string? FullName,
    DateOnly? DateOfBirth,
    string? Allergies,
    string? PinnedNote,
    ConsultationVisitDto? Visit,
    IReadOnlyList<ConsultationVisitDto> History);

/// <summary>Replace the patient's pinned note (FR-131). Null or blank clears it.</summary>
public sealed record UpdatePinnedNoteRequest(string? PinnedNote);

public sealed record PinnedNoteResponse(string? PinnedNote);

public sealed class UpdatePinnedNoteRequestValidator : AbstractValidator<UpdatePinnedNoteRequest>
{
    public UpdatePinnedNoteRequestValidator()
    {
        RuleFor(x => x.PinnedNote).MaximumLength(2000);
    }
}

public sealed class CreateVisitRequestValidator : AbstractValidator<CreateVisitRequest>
{
    public CreateVisitRequestValidator()
    {
        // Diagnosis is optional (the consultation screen records a free note only).
        RuleFor(x => x.Diagnosis).MaximumLength(2000);
        RuleFor(x => x.Notes).MaximumLength(8000);
    }
}

public sealed class UpdateVisitRequestValidator : AbstractValidator<UpdateVisitRequest>
{
    public UpdateVisitRequestValidator()
    {
        RuleFor(x => x.Diagnosis).MaximumLength(2000);
        RuleFor(x => x.Notes).MaximumLength(8000);
    }
}

public sealed class IssuePrescriptionRequestValidator : AbstractValidator<IssuePrescriptionRequest>
{
    public IssuePrescriptionRequestValidator()
    {
        // Only the drug name is required; a doctor may add a bare line with no dose/frequency/duration.
        RuleFor(x => x.Drug).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Dose).MaximumLength(100);
        RuleFor(x => x.Frequency).MaximumLength(100);
        RuleFor(x => x.Duration).MaximumLength(100);
    }
}

public sealed class UpsertConsultationRequestValidator : AbstractValidator<UpsertConsultationRequest>
{
    public UpsertConsultationRequestValidator()
    {
        RuleFor(x => x.Diagnosis).MaximumLength(2000);
        RuleFor(x => x.Notes).MaximumLength(8000);
        RuleForEach(x => x.Prescriptions).ChildRules(line =>
        {
            line.RuleFor(p => p.Drug).NotEmpty().MaximumLength(200);
            line.RuleFor(p => p.Dose).MaximumLength(100);
            line.RuleFor(p => p.Frequency).MaximumLength(100);
            line.RuleFor(p => p.Duration).MaximumLength(100);
        });
    }
}

public sealed class UpdatePatientProfileRequestValidator : AbstractValidator<UpdatePatientProfileRequest>
{
    public UpdatePatientProfileRequestValidator()
    {
        RuleFor(x => x.FullName).MaximumLength(200);
        RuleFor(x => x.BloodType).MaximumLength(20);
        RuleFor(x => x.ChronicConditions).MaximumLength(2000);
        RuleFor(x => x.Allergies).MaximumLength(2000);
        RuleFor(x => x.CurrentMedications).MaximumLength(2000);
    }
}
