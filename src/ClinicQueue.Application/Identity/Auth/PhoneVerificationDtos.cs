using System.Security.Cryptography;
using System.Text;
using FluentValidation;

namespace ClinicQueue.Application.Identity.Auth;

public sealed record RequestPhoneVerificationRequest(string Phone);

public sealed record CompletePhoneVerificationRequest(
    string Phone,
    string Code,
    string Password,
    bool AcceptTerms = false,
    string? TermsVersion = null);

public sealed class RequestPhoneVerificationRequestValidator : AbstractValidator<RequestPhoneVerificationRequest>
{
    public RequestPhoneVerificationRequestValidator()
    {
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(PhoneVerificationRules.MaxPhoneLength);
    }
}

public sealed class CompletePhoneVerificationRequestValidator : AbstractValidator<CompletePhoneVerificationRequest>
{
    public CompletePhoneVerificationRequestValidator()
    {
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(PhoneVerificationRules.MaxPhoneLength);
        RuleFor(x => x.Code)
            .NotEmpty()
            .Matches($"^[0-9]{{{PhoneVerificationRules.CodeLength}}}$")
            .WithMessage($"Code must be {PhoneVerificationRules.CodeLength} digits.");
        this.RequireNewPassword(x => x.Password);
        this.RequireAcceptance(x => x.AcceptTerms, x => x.TermsVersion);
    }
}

public static class PhoneVerificationRules
{
    public const int CodeLength = 6;
    public const int MaxPhoneLength = 320;
    public const int MaxAttempts = 5;
    public const int MaxRequestsPerHour = 5;

    /// <summary>Total verification attempts per phone per hour across every code issued to it.</summary>
    public const int MaxAttemptsPerPhonePerHour = 10;
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MinRequestInterval = TimeSpan.FromSeconds(60);

    /// <summary>Generic message for every wrong / expired / burned / unknown-code outcome.</summary>
    public const string InvalidCodeMessage = "Invalid or expired code";
}

/// <summary>Code generation and keyed hashing. The code is never stored or compared in the clear.</summary>
public static class PhoneVerificationCodes
{
    /// <summary>Cryptographically random, zero-padded numeric code.</summary>
    public static string Generate() =>
        RandomNumberGenerator.GetInt32(0, (int)Math.Pow(10, PhoneVerificationRules.CodeLength))
            .ToString($"D{PhoneVerificationRules.CodeLength}", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Hex HMAC-SHA256(pepper, phone ":" code). Binding the phone stops cross-phone hash reuse.</summary>
    public static string Hash(string pepper, string phone, string code) =>
        Convert.ToHexString(Compute(pepper, phone, code));

    /// <summary>Constant-time comparison of a presented code against a stored hash.</summary>
    public static bool Verify(string pepper, string phone, string code, string storedHash)
    {
        var expected = Compute(pepper, phone, code);
        byte[] stored;
        try
        {
            stored = Convert.FromHexString(storedHash);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expected, stored);
    }

    private static byte[] Compute(string pepper, string phone, string code) =>
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(pepper), Encoding.UTF8.GetBytes($"{phone}:{code}"));
}
