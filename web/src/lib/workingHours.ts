/**
 * Clinic working hours as exposed by `GET /clinics/{id}/booking-policy`
 * (`{"sun":{"open":"09:00","close":"17:00"}, ...}`, open days only; `null` = not configured).
 * Mirrors the server policy (ClinicWorkingHours): a missing day is closed, [open, close) is open,
 * and bookings are only blocked on a closed day or once today's closing time has passed.
 */

export const WEEK_DAY_KEYS = ["sat", "sun", "mon", "tue", "wed", "thu", "fri"] as const;
export type WeekDayKey = (typeof WEEK_DAY_KEYS)[number];

export type WorkingDay = { open: string; close: string };
export type ClinicWorkingHours = Partial<Record<WeekDayKey, WorkingDay>>;

/** `closed` = no hours today, `closedNow` = today's hours are over, `open` = bookable (or hours unset). */
export type BookingAvailability = "open" | "closed" | "closedNow";

const JS_DAY_KEYS: readonly WeekDayKey[] = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
const TIME_RE = /^([01]\d|2[0-3]):[0-5]\d$/;

/** Normalizes the API value; anything that is not an object of valid days yields `null` (unconfigured). */
export function parseClinicWorkingHours(raw: unknown): ClinicWorkingHours | null {
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) return null;
  const hours: ClinicWorkingHours = {};
  for (const day of WEEK_DAY_KEYS) {
    const entry = (raw as Record<string, unknown>)[day] as
      | { open?: unknown; close?: unknown }
      | undefined;
    if (
      entry &&
      typeof entry.open === "string" &&
      typeof entry.close === "string" &&
      TIME_RE.test(entry.open) &&
      TIME_RE.test(entry.close)
    ) {
      hours[day] = { open: entry.open, close: entry.close };
    }
  }
  return hours;
}

function localDayAndTime(now: Date, timeZone: string): { day: WeekDayKey; time: string } {
  const parts = new Intl.DateTimeFormat("en-US", {
    timeZone,
    weekday: "short",
    hour: "2-digit",
    minute: "2-digit",
    hourCycle: "h23",
  }).formatToParts(now);
  const weekday = parts.find((p) => p.type === "weekday")?.value ?? "Sun";
  const hour = parts.find((p) => p.type === "hour")?.value ?? "00";
  const minute = parts.find((p) => p.type === "minute")?.value ?? "00";
  const day = JS_DAY_KEYS.find((k) => weekday.toLowerCase().startsWith(k)) ?? "sun";
  return { day, time: `${hour}:${minute}` };
}

export function bookingAvailability(
  hours: ClinicWorkingHours | null | undefined,
  timeZone: string,
  now: Date = new Date(),
): BookingAvailability {
  if (!hours) return "open";
  const { day, time } = localDayAndTime(now, timeZone);
  const today = hours[day];
  if (!today) return "closed";
  return time >= today.close ? "closedNow" : "open";
}

/** True when `now` is not inside today's [open, close) window (or hours exist and today is closed). */
export function isOutsideWorkingHours(
  hours: ClinicWorkingHours | null | undefined,
  timeZone: string,
  now: Date = new Date(),
): boolean {
  if (!hours) return false;
  const { day, time } = localDayAndTime(now, timeZone);
  const today = hours[day];
  return !today || time < today.open || time >= today.close;
}
