using ClinicQueue.Application.Abstractions;
using ClinicQueue.Application.Platform;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicQueue.UnitTests.Platform;

public sealed class ClinicWorkingHoursTests
{
    // 2030-01-06 is a Sunday, 2030-01-05 a Saturday.
    private const string SunToThu =
        """{"version":1,"days":{"sun":{"open":"09:00","close":"17:00"},"mon":{"open":"09:00","close":"17:00"},"thu":{"open":"10:00","close":"14:30"}}}""";

    private static readonly DateOnly Saturday = new(2030, 1, 5);
    private static readonly DateOnly Sunday = new(2030, 1, 6);

    [Fact]
    public void Day_missing_from_json_is_closed()
    {
        var hours = ClinicWorkingHours.Parse(SunToThu);

        hours.IsOpenOn(Saturday).Should().BeFalse();
        hours.IsOpenOn(Sunday).Should().BeTrue();
        hours.IsWithinHours(Saturday.ToDateTime(new TimeOnly(12, 0))).Should().BeFalse();
    }

    [Theory]
    [InlineData(8, 59, false)]
    [InlineData(9, 0, true)]
    [InlineData(12, 0, true)]
    [InlineData(16, 59, true)]
    [InlineData(17, 0, false)]
    [InlineData(23, 30, false)]
    public void Open_day_is_within_hours_only_between_open_inclusive_and_close_exclusive(
        int hour, int minute, bool expected)
    {
        var hours = ClinicWorkingHours.Parse(SunToThu);

        hours.IsWithinHours(Sunday.ToDateTime(new TimeOnly(hour, minute))).Should().Be(expected);
    }

    [Theory]
    [InlineData(8, 0, false)]
    [InlineData(16, 59, false)]
    [InlineData(17, 0, true)]
    [InlineData(22, 0, true)]
    public void Past_closing_is_true_only_at_or_after_close_not_before_open(int hour, int minute, bool expected)
    {
        var hours = ClinicWorkingHours.Parse(SunToThu);

        hours.IsPastClosing(Sunday.ToDateTime(new TimeOnly(hour, minute))).Should().Be(expected);
    }

    [Fact]
    public void Utc_instant_near_midnight_resolves_to_the_clinic_local_day()
    {
        // 22:30 UTC on Sat 2030-01-05 is 00:30 Sun 2030-01-06 in Africa/Cairo (UTC+2 in January).
        var utc = new DateTime(2030, 1, 5, 22, 30, 0, DateTimeKind.Utc);
        var hours = ClinicWorkingHours.Parse(SunToThu);

        var local = ClinicClock.LocalNow("Africa/Cairo", utc);

        DateOnly.FromDateTime(local).Should().Be(Sunday);
        hours.IsOpenOn(DateOnly.FromDateTime(local)).Should().BeTrue();
        hours.IsWithinHours(local).Should().BeFalse("it is 00:30, before opening");
        hours.IsPastClosing(local).Should().BeFalse();
        hours.IsOpenOn(DateOnly.FromDateTime(utc)).Should().BeFalse("the UTC date is Saturday, which is closed");
    }

    [Fact]
    public void Unknown_timezone_falls_back_to_cairo()
    {
        var utc = new DateTime(2030, 1, 6, 10, 0, 0, DateTimeKind.Utc);

        ClinicClock.LocalNow("Not/AZone", utc).Hour.Should().Be(12);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"days":"x"}""")]
    [InlineData("""{"days":{"sun":{"open":"9am","close":"17:00"}}}""")]
    [InlineData("""{"days":{"sun":{"open":"17:00","close":"09:00"}}}""")]
    public void Null_empty_or_invalid_json_means_no_hours_configured_and_allows_everything(string? json)
    {
        var hours = ClinicWorkingHours.Parse(json, NullLogger.Instance);

        hours.IsConfigured.Should().BeFalse();
        hours.IsOpenOn(Saturday).Should().BeTrue();
        hours.IsWithinHours(Saturday.ToDateTime(new TimeOnly(3, 0))).Should().BeTrue();
        hours.IsPastClosing(Saturday.ToDateTime(new TimeOnly(23, 0))).Should().BeFalse();
        hours.ToDayMap().Should().BeNull();
    }

    [Fact]
    public void Invalid_json_logs_a_warning_only_once()
    {
        var logger = new CountingLogger();
        var json = $"not json {Guid.NewGuid()}";

        ClinicWorkingHours.Parse(json, logger);
        ClinicWorkingHours.Parse(json, logger);

        logger.Warnings.Should().Be(1);
    }

    [Fact]
    public void Day_map_lists_only_open_days_in_normalized_form()
    {
        var map = ClinicWorkingHours.Parse(SunToThu).ToDayMap();

        map.Should().NotBeNull();
        map!.Keys.Should().BeEquivalentTo("sun", "mon", "thu");
        map["thu"].Should().Be(new WorkingDayDto("10:00", "14:30"));
    }

    private sealed class CountingLogger : ILogger
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }
}
