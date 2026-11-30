import { describe, expect, it } from "vitest";

import {
  clampStepIndex,
  defaultWeeklyHours,
  invalidWorkingDays,
  normalizeHexColor,
  parseWorkingHours,
  serializeWorkingHours,
  stepIndexFromParam,
  stepProgress,
} from "./onboardingState";

describe("step navigation", () => {
  it("resolves step names, 1-based numbers, and falls back to the first step", () => {
    expect(stepIndexFromParam("rules")).toBe(1);
    expect(stepIndexFromParam("4")).toBe(3);
    expect(stepIndexFromParam("0")).toBe(0);
    expect(stepIndexFromParam("99")).toBe(0);
    expect(stepIndexFromParam("nonsense")).toBe(0);
    expect(stepIndexFromParam(null)).toBe(0);
  });

  it("clamps and reports progress", () => {
    expect(clampStepIndex(-3)).toBe(0);
    expect(clampStepIndex(10)).toBe(3);
    expect(stepProgress(0)).toEqual({ current: 1, total: 4, percent: 25 });
    expect(stepProgress(3)).toEqual({ current: 4, total: 4, percent: 100 });
  });
});

describe("working hours", () => {
  it("round-trips only the open days", () => {
    const hours = defaultWeeklyHours();
    hours.fri = { enabled: true, open: "10:00", close: "14:00" };
    hours.sun.enabled = false;

    const json = serializeWorkingHours(hours);
    const days = (JSON.parse(json) as { days: Record<string, unknown> }).days;
    expect(Object.keys(days)).not.toContain("sun");
    expect(days.fri).toEqual({ open: "10:00", close: "14:00" });

    const parsed = parseWorkingHours(json);
    expect(parsed.fri).toEqual({ enabled: true, open: "10:00", close: "14:00" });
    expect(parsed.sun.enabled).toBe(false);
    expect(parsed.sat.enabled).toBe(false);
  });

  it("falls back to defaults for missing or malformed JSON", () => {
    expect(parseWorkingHours(null)).toEqual(defaultWeeklyHours());
    expect(parseWorkingHours("not json")).toEqual(defaultWeeklyHours());
    expect(parseWorkingHours('{"days":"x"}')).toEqual(defaultWeeklyHours());
  });

  it("treats a day with a bad time as closed when parsing", () => {
    const parsed = parseWorkingHours('{"days":{"mon":{"open":"9am","close":"17:00"}}}');
    expect(parsed.mon.enabled).toBe(false);
  });

  it("flags open days that close at or before they open", () => {
    const hours = defaultWeeklyHours();
    hours.mon = { enabled: true, open: "17:00", close: "09:00" };
    hours.tue = { enabled: true, open: "09:00", close: "09:00" };
    hours.fri = { enabled: false, open: "17:00", close: "09:00" };
    expect(invalidWorkingDays(hours)).toEqual(["mon", "tue"]);
    expect(invalidWorkingDays(defaultWeeklyHours())).toEqual([]);
  });
});

describe("normalizeHexColor", () => {
  it("accepts 3 and 6 digit hex with or without #", () => {
    expect(normalizeHexColor("#1B3A6B")).toBe("#1b3a6b");
    expect(normalizeHexColor("abc")).toBe("#aabbcc");
    expect(normalizeHexColor(" #FFF ")).toBe("#ffffff");
  });

  it("rejects anything else", () => {
    expect(normalizeHexColor("")).toBeNull();
    expect(normalizeHexColor("#12")).toBeNull();
    expect(normalizeHexColor("red")).toBeNull();
    expect(normalizeHexColor("#12345g")).toBeNull();
  });
});
