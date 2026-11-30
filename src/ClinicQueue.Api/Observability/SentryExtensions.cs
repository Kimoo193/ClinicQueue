using System.Reflection;
using ClinicQueue.Domain.Common;
using Sentry;
using Sentry.Extensibility;

namespace ClinicQueue.Api.Observability;

/// <summary>
/// Optional Sentry error tracking. Fully inert unless <c>Sentry:Dsn</c> (env <c>Sentry__Dsn</c>) is set.
/// This system handles health data, so every event passes through <see cref="SentryScrubber"/>.
/// </summary>
public static class SentryExtensions
{
    public static bool IsSentryEnabled(this IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration["Sentry:Dsn"]);

    public static WebApplicationBuilder AddClinicQueueSentry(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.IsSentryEnabled())
        {
            return builder;
        }

        var config = builder.Configuration;
        builder.WebHost.UseSentry(options =>
        {
            options.Dsn = config["Sentry:Dsn"];
            options.Environment = string.IsNullOrWhiteSpace(config["Sentry:Environment"])
                ? builder.Environment.EnvironmentName
                : config["Sentry:Environment"];
            options.Release = Assembly.GetEntryAssembly()?
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            // Tracing is hard-off: spans from EF/Npgsql can embed SQL text and parameters (PHI).
            options.TracesSampleRate = 0.0;
            options.DisableDiagnosticSourceIntegration();
            options.ProfilesSampleRate = 0.0;

            options.SendDefaultPii = false;
            options.MaxRequestBodySize = RequestSize.None;

            options.SetBeforeSend(SentryScrubber.ScrubEvent);
            options.SetBeforeBreadcrumb(SentryScrubber.FilterBreadcrumb);
            options.SetBeforeSendTransaction(SentryScrubber.ScrubTransaction);
        });

        return builder;
    }

    /// <summary>Tags events with the opaque clinic GUID from the JWT-derived tenant. Never user id/email.</summary>
    public static IApplicationBuilder UseClinicQueueSentryTenantTag(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var tenant = context.RequestServices.GetService<ITenantProvider>();
            if (tenant?.ClinicId is { } clinicId)
            {
                SentrySdk.ConfigureScope(scope => scope.SetTag("clinic_id", clinicId.ToString()));
            }

            await next();
        });
}

public static class SentryScrubber
{
    public const string Redacted = "[redacted]";

    private static readonly HashSet<string> AllowedContexts =
        new(StringComparer.OrdinalIgnoreCase) { "runtime", "os", "app", "device", "trace" };

    public static SentryEvent? ScrubEvent(SentryEvent evt, SentryHint hint)
    {
        ScrubRequestAndUser(evt.Request, evt);

        // Exception text may embed values (e.g. Npgsql "Key (EmailOrPhone)=(0101234567)").
        // Keep type, module, stack and mechanism type/handled only.
        if (evt.SentryExceptions is { } exceptions)
        {
            foreach (var ex in exceptions)
            {
                ex.Value = Redacted;
                ex.Mechanism?.Data.Clear();
                ex.Mechanism?.Meta.Clear();
            }
        }

        evt.Message = null;
        evt.Logger = null;
        foreach (var key in evt.Contexts.Keys.Where(k => !AllowedContexts.Contains(k)).ToList())
        {
            evt.Contexts.Remove(key);
        }

        // Extra is a read-only view; overwrite each value (breadcrumbs are all dropped by FilterBreadcrumb).
        foreach (var key in evt.Extra.Keys.ToList())
        {
            evt.SetExtra(key, null);
        }

        return evt;
    }

    public static SentryTransaction? ScrubTransaction(SentryTransaction tx, SentryHint hint)
    {
        ScrubRequestAndUser(tx.Request, tx);
        tx.Description = null;
        foreach (var key in tx.Data.Keys.ToList())
        {
            tx.SetData(key, null);
        }

        foreach (var span in tx.Spans)
        {
            span.Description = null;
            foreach (var key in span.Data.Keys.ToList())
            {
                span.SetData(key, null);
            }
        }

        return tx;
    }

    /// <summary>Deny by default: no breadcrumb category is known to be PHI-free, so none are kept.</summary>
    public static Breadcrumb? FilterBreadcrumb(Breadcrumb crumb, SentryHint hint) => null;

    private static void ScrubRequestAndUser(SentryRequest request, IEventLike target)
    {
        request.Data = null;
        request.Cookies = null;
        request.QueryString = null;
        request.Url = null; // may carry raw path ids; the route template is kept via TransactionName
        request.Headers.Clear();
        request.Env.Clear();
        request.Other.Clear();
        target.User = new SentryUser();
    }
}
