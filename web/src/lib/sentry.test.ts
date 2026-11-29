import type { Breadcrumb, ErrorEvent } from "@sentry/react";
import { describe, expect, it } from "vitest";

import { beforeBreadcrumb, beforeSend } from "./sentry";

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

describe("sentry beforeBreadcrumb", () => {
  it("drops console breadcrumbs", () => {
    expect(beforeBreadcrumb({ category: "console", message: "patient Jane" })).toBeNull();
  });

  it("keeps only method and status for fetch/xhr breadcrumbs", () => {
    const crumb: Breadcrumb = {
      category: "fetch",
      data: { url: "/api?q=Jane", method: "POST", status_code: 500, body: "x" },
    };
    expect(beforeBreadcrumb(crumb)?.data).toEqual({
      method: "POST",
      status_code: 500,
    });
  });

  it("strips query strings from navigation breadcrumbs", () => {
    const out = beforeBreadcrumb({
      category: "navigation",
      data: { from: "/a?x=1", to: "/b?name=Jane" },
    });
    expect(out?.data).toEqual({ from: "/a", to: "/b" });
  });
});
