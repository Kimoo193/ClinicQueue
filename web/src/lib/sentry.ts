import * as Sentry from "@sentry/react";

export const REDACTED = "[redacted]";

/** Strips the query string and fragment from a URL, keeping origin + path. */
function stripQuery(url: string): string {
  return url.split(/[?#]/, 1)[0] ?? url;
}

/**
 * Removes anything that could carry PHI before an event leaves the browser:
 * user data, exception text, request query strings/cookies/headers/bodies and URL query strings.
 */
export function beforeSend<T extends Sentry.ErrorEvent>(event: T): T {
  delete event.user;
  delete event.extra;
  delete event.contexts?.["custom"];
  delete event.breadcrumbs;
  // Error text may embed PHI (names, phones in API error messages): keep type + stack only.
  for (const exception of event.exception?.values ?? []) {
    exception.value = REDACTED;
  }
  if (event.message !== undefined) event.message = REDACTED;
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

/** Deny by default: no breadcrumb category is known to be PHI-free, so none are kept. */
export const beforeBreadcrumb: (breadcrumb: Sentry.Breadcrumb) => null = () => null;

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
