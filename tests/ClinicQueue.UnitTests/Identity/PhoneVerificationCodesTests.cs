using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Infrastructure.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace ClinicQueue.UnitTests.Identity;

public sealed class PhoneVerificationCodesTests
{
    private const string Pepper = "unit-test-pepper-0123456789abcdef-xyz";

    [Fact]
    public void Generate_returns_six_digit_numeric_codes()
    {
        for (var i = 0; i < 200; i++)
        {
            PhoneVerificationCodes.Generate().Should().MatchRegex(@"^\d{6}$");
        }
    }

    [Fact]
    public void Hash_is_deterministic_hex_and_never_contains_the_code()
    {
        var hash = PhoneVerificationCodes.Hash(Pepper, "01012345678", "123456");

        hash.Should().Be(PhoneVerificationCodes.Hash(Pepper, "01012345678", "123456"));
        hash.Should().MatchRegex("^[0-9A-F]{64}$").And.NotContain("123456");
    }

    [Fact]
    public void Verify_accepts_matching_code_and_rejects_wrong_code_phone_or_pepper()
    {
        var hash = PhoneVerificationCodes.Hash(Pepper, "01012345678", "123456");

        PhoneVerificationCodes.Verify(Pepper, "01012345678", "123456", hash).Should().BeTrue();
        PhoneVerificationCodes.Verify(Pepper, "01012345678", "123457", hash).Should().BeFalse();
        PhoneVerificationCodes.Verify(Pepper, "01099999999", "123456", hash).Should().BeFalse();
        PhoneVerificationCodes.Verify(Pepper + "x", "01012345678", "123456", hash).Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-hex")]
    [InlineData("ABCD")]
    public void Verify_rejects_malformed_stored_hashes_without_throwing(string stored)
    {
        PhoneVerificationCodes.Verify(Pepper, "01012345678", "123456", stored).Should().BeFalse();
    }

    [Theory]
    [InlineData("Production", false, false)]
    [InlineData("Production", true, true)]
    [InlineData("Staging", false, false)]
    [InlineData("Development", false, true)]
    public void Settings_availability_requires_provider_outside_development(string env, bool provider, bool expected)
    {
        var values = new Dictionary<string, string?>
        {
            ["Sms:CodePepper"] = Pepper,
            ["Sms:Provider"] = provider ? "twilio" : null,
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        new PhoneVerificationSettings(config, new FakeEnv(env)).IsAvailable.Should().Be(expected);
    }

    [Fact]
    public void Settings_are_unavailable_without_a_long_enough_pepper_outside_development()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Sms:Provider"] = "twilio", ["Sms:CodePepper"] = "short" })
            .Build();

        new PhoneVerificationSettings(config, new FakeEnv("Production")).IsAvailable.Should().BeFalse();
    }

    private sealed class FakeEnv(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
