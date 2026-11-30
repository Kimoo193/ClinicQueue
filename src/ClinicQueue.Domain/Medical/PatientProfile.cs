using ClinicQueue.Domain.Common;
using ClinicQueue.Domain.Identity;

namespace ClinicQueue.Domain.Medical;

/// <summary>Per-clinic medical summary for a patient (FR-080).</summary>
public class PatientProfile : ClinicScopedEntity
{
    public Guid ClinicMembershipId { get; set; }

    public ClinicMembership ClinicMembership { get; set; } = null!;

    /// <summary>Patient's display name for the clinical record (per-clinic, tenant-scoped PII).</summary>
    public string? FullName { get; set; }

    /// <summary>Date of birth; age is derived from this for the consultation view.</summary>
    public DateOnly? DateOfBirth { get; set; }

    public string? BloodType { get; set; }

    public string? ChronicConditions { get; set; }

    public string? Allergies { get; set; }

    public string? CurrentMedications { get; set; }

    /// <summary>
    /// Doctor's private reminder about this patient, surfaced on every consultation (FR-131).
    /// Clinical detail: never exposed in any patient-facing response (FR-126/128).
    /// </summary>
    public string? PinnedNote { get; set; }
}
