import type { ErrorEvent } from "@sentry/react";
import { describe, expect, it } from "vitest";

import { REDACTED, beforeBreadcrumb, beforeSend } from "./sentry";

describe("sentry beforeSend", () => {
  it("strips user data and request query/cookies/headers/body", () => {
    const event = {
      user: { id: "1", email: "a@b.com", ip_address: "1.2.3.4" },
      request: {
        url: "https://app.test/patients/42?name=Jane#x",
        query_string: "name=Jane",
        cookies: { s: "1" },
        headers: { Authorization: "Bearer x" },
        data: { diagnosis: "secret" },
      },
    } as unknown as ErrorEvent;

    const out = beforeSend(event);

    expect(out.user).toBeUndefined();
    expect(out.request?.url).toBe("https://app.test/patients/42");
    expect(out.request?.query_string).toBeUndefined();
    expect(out.request?.cookies).toBeUndefined();
    expect(out.request?.headers).toBeUndefined();
    expect(out.request?.data).toBeUndefined();
  });
});

describe("sentry beforeSend redaction", () => {
  it("redacts exception values and message but keeps the type", () => {
    const event = {
      message: "patient 0101234567 failed",
      extra: { phone: "0101234567" },
      breadcrumbs: [{ category: "ui.click" }],
      exception: {
        values: [{ type: "ApiError", value: "Key (EmailOrPhone)=(0101234567) exists" }],
      },
    } as unknown as ErrorEvent;

    const out = beforeSend(event);

    expect(out.exception?.values?.[0]?.type).toBe("ApiError");
    expect(out.exception?.values?.[0]?.value).toBe(REDACTED);
    expect(JSON.stringify(out)).not.toContain("0101234567");
    expect(out.extra).toBeUndefined();
    expect(out.breadcrumbs).toBeUndefined();
  });
});

describe("sentry beforeBreadcrumb", () => {
  it.each(["console", "fetch", "xhr", "navigation", "ui.click"])(
    "drops %s breadcrumbs (deny by default)",
    (category) => {
      expect(beforeBreadcrumb({ category, data: { url: "/a?name=Jane" } })).toBeNull();
    },
  );
});
