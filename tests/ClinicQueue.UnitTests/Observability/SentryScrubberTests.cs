using ClinicQueue.Api.Observability;
using FluentAssertions;
using Sentry;
using Sentry.Protocol;

namespace ClinicQueue.UnitTests.Observability;

public sealed class SentryScrubberTests
{
    private const string PgMessage =
        "23505: duplicate key value violates unique constraint. Key (EmailOrPhone)=(0101234567) already exists.";

    [Fact]
    public void ScrubEvent_RemovesRequestDataAndUserButKeepsMethodAndRoute()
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
        evt.Request.Env["REMOTE_ADDR"] = "1.2.3.4";

        var result = SentryScrubber.ScrubEvent(evt, new SentryHint())!;

        result.Request.Data.Should().BeNull();
        result.Request.Cookies.Should().BeNull();
        result.Request.QueryString.Should().BeNull();
        result.Request.Url.Should().BeNull();
        result.Request.Headers.Should().BeEmpty();
        result.Request.Env.Should().BeEmpty();
        result.User.Id.Should().BeNull();
        result.User.Email.Should().BeNull();
        result.User.IpAddress.Should().BeNull();
        result.Request.Method.Should().Be("POST");
        result.TransactionName.Should().Be("POST /api/v{version}/clinics/{id}/visits");
    }

    [Fact]
    public void ScrubEvent_RedactsExceptionValueButKeepsType()
    {
        var evt = new SentryEvent();
        evt.SentryExceptions = [new SentryException { Type = "PostgresException", Value = PgMessage }];

        var result = SentryScrubber.ScrubEvent(evt, new SentryHint())!;

        var ex = result.SentryExceptions!.Single();
        ex.Type.Should().Be("PostgresException");
        ex.Value.Should().Be(SentryScrubber.Redacted);
        ex.Value.Should().NotContain("0101234567");
    }

    [Fact]
    public void ScrubEvent_RedactsRealExceptionAndClearsMessageExtraAndContexts()
    {
        var evt = new SentryEvent(new InvalidOperationException(PgMessage));
        evt.Message = new SentryMessage { Formatted = "patient 0101234567 failed", Message = "patient {Phone} failed" };
        evt.SetExtra("phone", "0101234567");
        evt.Contexts["runtime"] = new Runtime { Name = ".NET" };
        evt.Contexts["custom"] = new Dictionary<string, string> { ["phone"] = "0101234567" };

        var result = SentryScrubber.ScrubEvent(evt, new SentryHint())!;

        result.Message.Should().BeNull();
        result.Extra.Values.Should().OnlyContain(v => v == null);
        result.Contexts.ContainsKey("runtime").Should().BeTrue();
        result.Contexts.ContainsKey("custom").Should().BeFalse();
    }

    [Fact]
    public void ScrubTransaction_StripsRequestUserAndSpanDescriptions()
    {
        SentryTransaction? result = null;
        using (SentrySdk.Init(o =>
        {
            o.Dsn = "https://key@o0.ingest.sentry.io/1";
            o.TracesSampleRate = 1.0;
            o.AutoSessionTracking = false;
            o.SetBeforeSendTransaction((tx, hint) =>
            {
                tx.Request.Url = "https://x/visits?name=Jane";
                tx.Request.Headers["Cookie"] = "s=1";
                tx.User = new SentryUser { Email = "a@b.com" };
                result = SentryScrubber.ScrubTransaction(tx, hint);
                return null; // never actually sent
            });
        }))
        {
            var transaction = SentrySdk.StartTransaction("POST /visits", "http.server");
            var span = transaction.StartChild("db.query", "select * from patients where phone = '0101234567'");
            span.SetData("db.statement", "select 0101234567");
            span.Finish();
            transaction.Finish();
        }

        result.Should().NotBeNull();
        result!.Spans.Should().NotBeEmpty();
        result.Request.Url.Should().BeNull();
        result.Request.Headers.Should().BeEmpty();
        result.User.Email.Should().BeNull();
        result.Spans.Should().OnlyContain(s => s.Description == null);
        result.Spans.SelectMany(s => s.Data.Values).Should().OnlyContain(v => v == null);
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Database.Command")]
    [InlineData("Npgsql.Command")]
    [InlineData("http")]
    [InlineData("ClinicQueue.Jobs")]
    public void FilterBreadcrumb_IsDenyByDefault(string category)
    {
        var crumb = new Breadcrumb("select * from patients", "query", category: category);

        SentryScrubber.FilterBreadcrumb(crumb, new SentryHint()).Should().BeNull();
    }
}
