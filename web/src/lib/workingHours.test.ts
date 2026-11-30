import { describe, expect, it } from "vitest";

import {
  bookingAvailability,
  isOutsideWorkingHours,
  parseClinicWorkingHours,
} from "./workingHours";

const hours = parseClinicWorkingHours({
  sun: { open: "09:00", close: "17:00" },
  mon: { open: "09:00", close: "17:00" },
});

// 2030-01-06 is a Sunday; Africa/Cairo is UTC+2 in January.
const at = (iso: string) => new Date(iso);

describe("parseClinicWorkingHours", () => {
  it("keeps valid days and drops malformed ones", () => {
    expect(
      parseClinicWorkingHours({
        sun: { open: "09:00", close: "17:00" },
        mon: { open: "9am", close: "17:00" },
        tue: "x",
      }),
    ).toEqual({ sun: { open: "09:00", close: "17:00" } });
  });

  it("treats null / non-objects as not configured", () => {
    expect(parseClinicWorkingHours(null)).toBeNull();
    expect(parseClinicWorkingHours("nope")).toBeNull();
    expect(parseClinicWorkingHours([])).toBeNull();
  });
});

describe("bookingAvailability", () => {
  it("is open when no hours are configured", () => {
    expect(bookingAvailability(null, "Africa/Cairo", at("2030-01-05T08:00:00Z"))).toBe("open");
  });

  it("is closed on a day with no hours", () => {
    expect(bookingAvailability(hours, "Africa/Cairo", at("2030-01-05T08:00:00Z"))).toBe("closed");
  });

  it("is open before opening and while open, closedNow from closing time on", () => {
    expect(bookingAvailability(hours, "Africa/Cairo", at("2030-01-06T05:00:00Z"))).toBe("open");
    expect(bookingAvailability(hours, "Africa/Cairo", at("2030-01-06T10:00:00Z"))).toBe("open");
    expect(bookingAvailability(hours, "Africa/Cairo", at("2030-01-06T14:59:00Z"))).toBe("open");
    expect(bookingAvailability(hours, "Africa/Cairo", at("2030-01-06T15:00:00Z"))).toBe("closedNow");
  });

  it("uses the clinic timezone for the local day (UTC Saturday night is Cairo Sunday)", () => {
    expect(bookingAvailability(hours, "Africa/Cairo", at("2030-01-05T22:30:00Z"))).toBe("open");
    expect(bookingAvailability(hours, "UTC", at("2030-01-05T22:30:00Z"))).toBe("closed");
  });
});

describe("isOutsideWorkingHours", () => {
  it("flags before opening, after closing and closed days; not when unset", () => {
    expect(isOutsideWorkingHours(hours, "Africa/Cairo", at("2030-01-06T05:00:00Z"))).toBe(true);
    expect(isOutsideWorkingHours(hours, "Africa/Cairo", at("2030-01-06T10:00:00Z"))).toBe(false);
    expect(isOutsideWorkingHours(hours, "Africa/Cairo", at("2030-01-06T15:00:00Z"))).toBe(true);
    expect(isOutsideWorkingHours(hours, "Africa/Cairo", at("2030-01-05T08:00:00Z"))).toBe(true);
    expect(isOutsideWorkingHours(null, "Africa/Cairo", at("2030-01-05T08:00:00Z"))).toBe(false);
  });
});
