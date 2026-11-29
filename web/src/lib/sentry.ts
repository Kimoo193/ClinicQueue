import * as Sentry from "@sentry/react";

/** Strips the query string and fragment from a URL, keeping origin + path. */
function stripQuery(url: string): string {
  return url.split(/[?#]/, 1)[0] ?? url;
}

/**
 * Removes anything that could carry PHI before an event leaves the browser:
 * user data, request query strings/cookies/headers/bodies and URL query strings.
 */
export function beforeSend<T extends Sentry.ErrorEvent>(event: T): T {
  delete event.user;
  if (event.request) {
    if (event.request.url) {
      event.request.url = stripQuery(event.request.url);
    }
    delete event.request.query_string;
    delete event.request.cookies;
    delete event.request.headers;
    delete event.request.data;
  }
  return event;
}

/** Drops console breadcrumbs and reduces network/navigation ones to non-PHI fields. */
export function beforeBreadcrumb(
  breadcrumb: Sentry.Breadcrumb,
): Sentry.Breadcrumb | null {
  if (breadcrumb.category === "console") return null;
  if (breadcrumb.category === "fetch" || breadcrumb.category === "xhr") {
    const { method, status_code } = (breadcrumb.data ?? {}) as {
      method?: string;
      status_code?: number;
    };
    return {
      ...breadcrumb,
      data: {
        ...(method ? { method } : {}),
        ...(status_code ? { status_code } : {}),
      },
    };
  }
  if (breadcrumb.category === "navigation" && breadcrumb.data) {
    const { from, to } = breadcrumb.data as { from?: string; to?: string };
    return {
      ...breadcrumb,
      data: {
        ...(from ? { from: stripQuery(from) } : {}),
        ...(to ? { to: stripQuery(to) } : {}),
      },
    };
  }
  return breadcrumb;
}

export const sentryEnabled = Boolean(import.meta.env.VITE_SENTRY_DSN);

/** Initialises Sentry only when VITE_SENTRY_DSN is set. No replay, no tracing, no PII. */
export function initSentry(): void {
  const dsn = import.meta.env.VITE_SENTRY_DSN;
  if (!dsn) return;
  Sentry.init({
    dsn,
    environment: import.meta.env.MODE,
    // v11 replaced sendDefaultPii with dataCollection, whose defaults collect everything: deny all.
    dataCollection: {
      userInfo: false,
      cookies: false,
      httpHeaders: false,
      httpBodies: [],
      urlQueryParams: false,
    },
    tracesSampleRate: 0,
    beforeSend,
    beforeBreadcrumb,
  });
}
