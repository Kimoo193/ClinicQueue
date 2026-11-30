using System.Linq.Expressions;
using FluentValidation;

namespace ClinicQueue.Application.Identity.Auth;

/// <summary>Single source of truth for the Privacy Policy / Terms of Service version users must accept.</summary>
public static class LegalDocuments
{
    public const string CurrentVersion = "2026-11";

    public const int MaxVersionLength = 20;

    /// <summary>True when the user has not accepted the current document version (never accepted, or version bumped).</summary>
    public static bool NeedsAcceptance(string? acceptedVersion) =>
        !string.Equals(acceptedVersion, CurrentVersion, StringComparison.Ordinal);

    /// <summary>Requires the explicit acceptance flag and the exact current document version.</summary>
    public static void RequireAcceptance<T>(
        this AbstractValidator<T> validator,
        Expression<Func<T, bool>> acceptTerms,
        Expression<Func<T, string?>> termsVersion)
    {
        validator.RuleFor(acceptTerms)
            .Equal(true)
            .WithMessage("You must accept the Terms of Service and Privacy Policy.");
        validator.RuleFor(termsVersion)
            .Equal(CurrentVersion)
            .WithMessage($"Terms version must be '{CurrentVersion}'.");
    }
}
