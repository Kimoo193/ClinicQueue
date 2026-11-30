using ClinicQueue.Application.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClinicQueue.Infrastructure.Notifications;

/// <summary>
/// SMS configuration (<c>Sms:*</c>; env <c>Sms__Provider</c>, <c>Sms__CodePepper</c>).
/// See docs/configuration.md "SMS / phone verification".
/// </summary>
public sealed class SmsOptions
{
    public const string SectionName = "Sms";
    public const int MinPepperLength = 32;

    /// <summary>Real SMS provider name. Empty => <see cref="LoggingSmsSender"/> (Development only is "available").</summary>
    public string? Provider { get; set; }

    /// <summary>Server-side HMAC key for hashing OTP codes. Env: <c>Sms__CodePepper</c>. Never commit.</summary>
    public string? CodePepper { get; set; }
}

/// <summary>
/// Availability rule: a real provider must be configured, except in Development where
/// <see cref="LoggingSmsSender"/> stands in. A pepper is always required, except that Development may
/// derive one from the JWT signing key so local setups work without extra configuration.
/// </summary>
public sealed class PhoneVerificationSettings : IPhoneVerificationSettings
{
    private readonly string? _pepper;

    public PhoneVerificationSettings(IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(SmsOptions.SectionName).Get<SmsOptions>() ?? new SmsOptions();
        var providerConfigured = !string.IsNullOrWhiteSpace(options.Provider);

        var pepper = options.CodePepper;
        if (string.IsNullOrWhiteSpace(pepper) && environment.IsDevelopment())
        {
            var jwtKey = configuration["Jwt:SigningKey"];
            if (!string.IsNullOrWhiteSpace(jwtKey))
            {
                pepper = "phone-verification:" + jwtKey;
            }
        }

        _pepper = pepper is { Length: >= SmsOptions.MinPepperLength } ? pepper : null;
        IsAvailable = _pepper is not null && (providerConfigured || environment.IsDevelopment());
    }

    public bool IsAvailable { get; }

    public string Pepper => _pepper ?? throw new InvalidOperationException("Phone verification is not available.");
}

/// <summary>
/// Development/test SMS sender. In Development it logs the code so local testing works; in any other
/// environment it logs only that a message was sent (masked phone) and NEVER the message body.
/// </summary>
public sealed class LoggingSmsSender : ISmsSender
{
    private readonly ILogger<LoggingSmsSender> _logger;
    private readonly IHostEnvironment _environment;

    public LoggingSmsSender(ILogger<LoggingSmsSender> logger, IHostEnvironment environment)
    {
        _logger = logger;
        _environment = environment;
    }

    public Task SendAsync(string phone, string message, CancellationToken cancellationToken = default)
    {
        if (_environment.IsDevelopment())
        {
            _logger.LogInformation("[DEV SMS] to {Phone}: {Message}", phone, message);
        }
        else
        {
            _logger.LogInformation("SMS sent to {MaskedPhone}.", Mask(phone));
        }

        return Task.CompletedTask;
    }

    private static string Mask(string phone) =>
        phone.Length <= 3 ? "***" : new string('*', phone.Length - 3) + phone[^3..];
}
