import { describe, expect, it } from "vitest";

import { absoluteSetupLink, inviteNoticeKey, whatsappShareUrl } from "./setupCode";

describe("inviteNoticeKey", () => {
  it("picks the note matching the invite outcome", () => {
    expect(inviteNoticeKey({ setupRequired: true, setupPendingElsewhere: false })).toBeNull();
    expect(inviteNoticeKey({ setupRequired: false, setupPendingElsewhere: false })).toBe("staffSetup.existingAccount");
    expect(inviteNoticeKey({ setupRequired: true, setupPendingElsewhere: true })).toBe("staffSetup.pendingElsewhere");
  });
});

describe("setupCode helpers", () => {
  it("joins origin and relative setup path without double slashes", () => {
    expect(absoluteSetupLink("https://app.example.com/", "/setup?token=abc")).toBe(
      "https://app.example.com/setup?token=abc",
    );
  });

  it("builds a wa.me share link with no phone number and an encoded message", () => {
    const url = whatsappShareUrl("Open https://app.example.com/setup?token=a-b_c now");
    expect(url.startsWith("https://wa.me/?text=")).toBe(true);
    expect(decodeURIComponent(url.slice("https://wa.me/?text=".length))).toBe(
      "Open https://app.example.com/setup?token=a-b_c now",
    );
  });
});
