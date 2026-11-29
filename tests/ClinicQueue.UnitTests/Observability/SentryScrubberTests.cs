using ClinicQueue.Api.Observability;
using FluentAssertions;
using Sentry;

namespace ClinicQueue.UnitTests.Observability;

public sealed class SentryScrubberTests
{
    [Fact]
    public void ScrubEvent_RemovesRequestDataAndUserButKeepsExceptionAndMethod()
    {
        var evt = new SentryEvent(new InvalidOperationException("boom"))
        {
            TransactionName = "POST /api/v{version}/clinics/{id}/visits",
            User = new SentryUser { Id = "u1", Email = "a@b.com", IpAddress = "1.2.3.4", Username = "x" },
        };
        evt.Request.Method = "POST";
        evt.Request.Url = "https://x/api/v1/clinics/abc?name=Jane";
        evt.Request.QueryString = "name=Jane";
        evt.Request.Cookies = "session=secret";
        evt.Request.Data = new { diagnosis = "secret" };
        evt.Request.Headers["Authorization"] = "Bearer abc";
        evt.Request.Headers["Cookie"] = "session=secret";
        evt.Request.Env["REMOTE_ADDR"] = "1.2.3.4";

        var result = SentryScrubber.ScrubEvent(evt, new SentryHint());

        result.Should().NotBeNull();
        result!.Request.Data.Should().BeNull();
        result.Request.Cookies.Should().BeNull();
        result.Request.QueryString.Should().BeNull();
        result.Request.Url.Should().BeNull();
        result.Request.Headers.Should().BeEmpty();
        result.Request.Env.Should().BeEmpty();
        result.User.Id.Should().BeNull();
        result.User.Email.Should().BeNull();
        result.User.IpAddress.Should().BeNull();
        result.User.Username.Should().BeNull();
        result.Request.Method.Should().Be("POST");
        result.TransactionName.Should().Be("POST /api/v{version}/clinics/{id}/visits");
        result.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("boom");
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Database.Command", true)]
    [InlineData("Npgsql.Command", true)]
    [InlineData("ClinicQueue.Jobs", false)]
    public void FilterBreadcrumb_DropsDataAccessBreadcrumbs(string category, bool dropped)
    {
        var crumb = new Breadcrumb("select * from patients", "query", category: category);

        var result = SentryScrubber.FilterBreadcrumb(crumb, new SentryHint());

        (result is null).Should().Be(dropped);
    }
}
