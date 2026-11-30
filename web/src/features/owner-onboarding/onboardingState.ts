/** Pure state helpers for the new-clinic setup wizard (kept UI-free so they are unit-testable). */

export const ONBOARDING_STEPS = ["profile", "rules", "staff", "share"] as const;
export type OnboardingStepId = (typeof ONBOARDING_STEPS)[number];

/** Index of a step from the `?step=` query value; unknown/garbage falls back to the first step. */
export function stepIndexFromParam(param: string | null): number {
  if (!param) return 0;
  const byName = ONBOARDING_STEPS.indexOf(param as OnboardingStepId);
  if (byName >= 0) return byName;
  const n = Number.parseInt(param, 10);
  if (Number.isInteger(n) && n >= 1 && n <= ONBOARDING_STEPS.length) return n - 1;
  return 0;
}

export function clampStepIndex(index: number): number {
  return Math.min(Math.max(index, 0), ONBOARDING_STEPS.length - 1);
}

export function stepProgress(index: number): {
  current: number;
  total: number;
  percent: number;
} {
  const i = clampStepIndex(index);
  const total = ONBOARDING_STEPS.length;
  return { current: i + 1, total, percent: Math.round(((i + 1) / total) * 100) };
}

/* ------------------------------ working hours ------------------------------ */

/** Egypt-style week order (Saturday first). */
export const WEEK_DAYS = ["sat", "sun", "mon", "tue", "wed", "thu", "fri"] as const;
export type WeekDay = (typeof WEEK_DAYS)[number];

export type DayHours = { enabled: boolean; open: string; close: string };
export type WeeklyHours = Record<WeekDay, DayHours>;

const DEFAULT_OPEN = "09:00";
const DEFAULT_CLOSE = "17:00";
const DEFAULT_OPEN_DAYS: readonly WeekDay[] = ["sun", "mon", "tue", "wed", "thu"];
const TIME_RE = /^([01]\d|2[0-3]):[0-5]\d$/;

export function defaultWeeklyHours(): WeeklyHours {
  const hours = {} as WeeklyHours;
  for (const day of WEEK_DAYS) {
    hours[day] = {
      enabled: DEFAULT_OPEN_DAYS.includes(day),
      open: DEFAULT_OPEN,
      close: DEFAULT_CLOSE,
    };
  }
  return hours;
}

/**
 * Parses the stored `WorkingHoursJson` (`{"version":1,"days":{"sun":{"open":"09:00","close":"17:00"}}}`;
 * only open days are present). Missing / malformed input yields the defaults so the editor always renders.
 */
export function parseWorkingHours(json: string | null | undefined): WeeklyHours {
  if (!json) return defaultWeeklyHours();
  try {
    const parsed = JSON.parse(json) as { days?: Record<string, unknown> } | null;
    const days = parsed?.days;
    if (!days || typeof days !== "object") return defaultWeeklyHours();
    const hours = defaultWeeklyHours();
    for (const day of WEEK_DAYS) {
      const entry = days[day] as { open?: unknown; close?: unknown } | undefined;
      if (
        entry &&
        typeof entry.open === "string" &&
        typeof entry.close === "string" &&
        TIME_RE.test(entry.open) &&
        TIME_RE.test(entry.close)
      ) {
        hours[day] = { enabled: true, open: entry.open, close: entry.close };
      } else {
        hours[day] = { ...hours[day], enabled: false };
      }
    }
    return hours;
  } catch {
    return defaultWeeklyHours();
  }
}

export function serializeWorkingHours(hours: WeeklyHours): string {
  const days: Record<string, { open: string; close: string }> = {};
  for (const day of WEEK_DAYS) {
    const h = hours[day];
    if (h.enabled) days[day] = { open: h.open, close: h.close };
  }
  return JSON.stringify({ version: 1, days });
}

/** Open days whose closing time is not after their opening time (or that have a malformed time). */
export function invalidWorkingDays(hours: WeeklyHours): WeekDay[] {
  return WEEK_DAYS.filter((day) => {
    const h = hours[day];
    if (!h.enabled) return false;
    if (!TIME_RE.test(h.open) || !TIME_RE.test(h.close)) return true;
    return h.close <= h.open;
  });
}

/* --------------------------------- colours --------------------------------- */

/** Normalises `#abc` / `#aabbcc` (any case, `#` optional) to lowercase `#rrggbb`; null when invalid. */
export function normalizeHexColor(input: string): string | null {
  const raw = input.trim().replace(/^#/, "");
  if (/^[0-9a-fA-F]{3}$/.test(raw)) {
    return `#${raw
      .split("")
      .map((c) => c + c)
      .join("")
      .toLowerCase()}`;
  }
  if (/^[0-9a-fA-F]{6}$/.test(raw)) return `#${raw.toLowerCase()}`;
  return null;
}
