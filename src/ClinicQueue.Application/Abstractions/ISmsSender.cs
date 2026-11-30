namespace ClinicQueue.Application.Abstractions;

/// <summary>Outbound SMS port. Implementations live in Infrastructure.</summary>
public interface ISmsSender
{
    Task SendAsync(string phone, string message, CancellationToken cancellationToken = default);
}

/// <summary>
/// Whether SMS phone verification can run in this deployment, and the server-side secret used to
/// hash codes. Unavailable (no provider outside Development, or no pepper) => endpoints answer 503.
/// </summary>
public interface IPhoneVerificationSettings
{
    bool IsAvailable { get; }

    /// <summary>HMAC key for code hashes. Only read when <see cref="IsAvailable"/> is true.</summary>
    string Pepper { get; }
}
