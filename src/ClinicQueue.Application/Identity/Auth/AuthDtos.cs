using FluentValidation;

namespace ClinicQueue.Application.Identity.Auth;

public sealed record RegisterRequest(
    string EmailOrPhone,
    string Password,
    Guid? ClinicId = null,
    bool AcceptTerms = false,
    string? TermsVersion = null);
public sealed record LoginRequest(string EmailOrPhone, string Password, Guid? ClinicId = null);

/// <summary>One clinic the user is an active member of (for the client's clinic switcher).</summary>
public sealed record ClinicMembershipSummary(Guid ClinicId, string ClinicName, string Role);

/// <summary>
/// Auth result. <see cref="Roles"/> and <see cref="ClinicId"/> describe the token's single active
/// tenant context; <see cref="Memberships"/> lists every clinic the user can switch to.
/// </summary>
public sealed record AuthUserResponse(
    Guid UserId,
    IReadOnlyList<string> Roles,
    Guid? ClinicId = null,
    IReadOnlyList<ClinicMembershipSummary>? Memberships = null,
    bool TermsAcceptanceRequired = false);

/// <summary>Accept the CURRENT Privacy Policy / Terms (first login of staff-provisioned accounts, or after a version bump).</summary>
public sealed record AcceptTermsRequest(bool AcceptTerms = false, string? TermsVersion = null);

public sealed class AcceptTermsRequestValidator : AbstractValidator<AcceptTermsRequest>
{
    public AcceptTermsRequestValidator() => this.RequireAcceptance(x => x.AcceptTerms, x => x.TermsVersion);
}

/// <summary>Anonymous: complete an invited staff member's account with the one-time setup code (T116).</summary>
public sealed record StaffSetupRequest(
    string Token,
    string Password,
    bool AcceptTerms = false,
    string? TermsVersion = null);

public sealed class StaffSetupRequestValidator : AbstractValidator<StaffSetupRequest>
{
    public StaffSetupRequestValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(200);
        this.RequireNewPassword(x => x.Password);
        this.RequireAcceptance(x => x.AcceptTerms, x => x.TermsVersion);
    }
}

/// <summary>Re-issue a tenant-scoped token for another clinic the user is a member of.</summary>
public sealed record SwitchClinicRequest(Guid ClinicId);

public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(x => x.EmailOrPhone).NotEmpty().MaximumLength(320);
        this.RequireNewPassword(x => x.Password);
        this.RequireAcceptance(x => x.AcceptTerms, x => x.TermsVersion);
    }
}

public static class PasswordRules
{
    /// <summary>Single source of truth for the password policy on every "set a password" request.</summary>
    public static void RequireNewPassword<T>(
        this AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string>> password) =>
        validator.RuleFor(password)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(128);
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.EmailOrPhone).NotEmpty().MaximumLength(320);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
    }
}
