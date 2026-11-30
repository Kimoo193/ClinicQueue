import { describe, expect, it } from "vitest";

import {
  absoluteInviteLink,
  joinStaffReturnTo,
  loginThenJoinUrl,
  whatsappShareUrl,
} from "./invitationLinks";

describe("invitationLinks", () => {
  it("joins origin and relative path without double slashes", () => {
    expect(absoluteInviteLink("https://app.example.com/", "/join-staff?code=abc")).toBe(
      "https://app.example.com/join-staff?code=abc",
    );
  });

  it("builds a wa.me share link with no phone number and an encoded message", () => {
    const message = "Open https://app.example.com/join-staff?code=a-b_c now";
    const url = whatsappShareUrl(message);
    expect(url.startsWith("https://wa.me/?text=")).toBe(true);
    expect(decodeURIComponent(url.slice("https://wa.me/?text=".length))).toBe(message);
  });

  it("round-trips the invitation code through login returnTo", () => {
    const login = new URL(loginThenJoinUrl("a-b_c"), "https://x.test");
    expect(login.pathname).toBe("/login");
    expect(login.searchParams.get("returnTo")).toBe(joinStaffReturnTo("a-b_c"));
    expect(joinStaffReturnTo("a-b_c")).toBe("/join-staff?code=a-b_c");
  });
});
