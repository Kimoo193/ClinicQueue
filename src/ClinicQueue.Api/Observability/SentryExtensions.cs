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
            options.TracesSampleRate = config.GetValue("Sentry:TracesSampleRate", 0.0);
            options.ProfilesSampleRate = 0.0;

            options.SendDefaultPii = false;
            options.MaxRequestBodySize = RequestSize.None;

            options.SetBeforeSend(SentryScrubber.ScrubEvent);
            options.SetBeforeBreadcrumb(SentryScrubber.FilterBreadcrumb);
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
    private static readonly string[] BlockedBreadcrumbCategories =
        ["Microsoft.EntityFrameworkCore", "Npgsql"];

    public static SentryEvent? ScrubEvent(SentryEvent evt, SentryHint hint)
    {
        var request = evt.Request;
        request.Data = null;
        request.Cookies = null;
        request.QueryString = null;
        request.Url = null; // may carry raw path ids; the route template is kept via TransactionName
        request.Headers.Clear();
        request.Env.Clear();
        request.Other.Clear();

        evt.User = new SentryUser();
        return evt;
    }

    public static Breadcrumb? FilterBreadcrumb(Breadcrumb crumb, SentryHint hint)
    {
        var category = crumb.Category;
        if (category is not null
            && BlockedBreadcrumbCategories.Any(b => category.StartsWith(b, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return crumb;
    }
}
