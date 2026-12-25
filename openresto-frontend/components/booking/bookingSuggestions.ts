import { formatTimeMinutes, MINUTES_PER_DAY, parseTimeMinutes } from "@/utils/clockTime";
import { getNowInTimezone } from "@/utils/date";
import {
  getBookablePeriodsForDate,
  getPeriodsForDate,
  isOpenOnDate,
  type HoursSource,
} from "@/utils/openingHours";
import { isWalkInOnlyOnDate, type WalkInSource } from "@/utils/walkIn";
import type { ServicePeriodDto } from "@/api/restaurants";

/* istanbul ignore next */
function addDays(dateStr: string, n: number): string {
  const [y, m, d] = dateStr.split("-").map(Number);
  return new Date(Date.UTC(y, m - 1, d + n)).toISOString().split("T")[0];
}

/**
 * The latest useful start on `dateStr`, in minutes from `dateStr`'s midnight: the day's last
 * booking time when it has one, otherwise 15 minutes before close (21:45 for a 22:00 close).
 * After-midnight booking times are offset by 24 hours so they stay ordered relative to
 * the opening time.
 *
 * @see [bookingSuggestions.test.ts](../../tests/components/booking/bookingSuggestions.test.ts)
 * — pins that a last booking time replaces the before-close margin and that overnight services
 * extend past midnight.
 */
function periodBounds(period: ServicePeriodDto): {
  open: number;
  close: number;
  latest: number;
} | null {
  const open = parseTimeMinutes(period.open ?? "");
  const rawClose = parseTimeMinutes(period.close ?? "");
  if (Number.isNaN(open) || Number.isNaN(rawClose)) return null;
  let close = rawClose;
  while (close <= open) close += MINUTES_PER_DAY;
  let latest = close - 15;
  if (period.lastBooking) {
    const rawCutoff = parseTimeMinutes(period.lastBooking);
    if (!Number.isNaN(rawCutoff)) {
      let cutoff = rawCutoff;
      while (cutoff < open) cutoff += MINUTES_PER_DAY;
      if (cutoff < close) latest = cutoff;
    }
  }
  return { open, close, latest };
}

export function latestStartMinutes(restaurant: HoursSource, dateStr: string): number {
  let latest = -Infinity;
  for (const period of getBookablePeriodsForDate(restaurant, dateStr)) {
    const bounds = periodBounds(period);
    if (bounds && bounds.latest > latest) latest = bounds.latest;
  }
  return latest === -Infinity ? NaN : latest;
}

/**
 * Pick the earliest scheduled start at or after the current moment in the restaurant timezone.
 * Respect weekly closures, exceptions, walk-in-only dates, the last-booking cutoff, booking
 * interval and minimum notice. Actual remaining table availability is resolved by the API.
 * A null result means that the configured book-ahead horizon has no schedulable slot.
 */
export function suggestNextBooking(
  restaurant: HoursSource &
    WalkInSource & {
      bookingSlotIntervalMinutes?: number | null;
      minBookingNoticeMinutes?: number | null;
      maxBookingDaysAhead?: number | null;
    },
  timezone: string
): { date: string; time: string } | null {
  if (restaurant.walkInOnly) return null;

  const now = getNowInTimezone(timezone);
  const startMinute = now.hours * 60 + now.minutes;
  const interval = [15, 30, 60].includes(restaurant.bookingSlotIntervalMinutes ?? 15)
    ? (restaurant.bookingSlotIntervalMinutes ?? 15)
    : 15;
  const notice = Math.max(0, restaurant.minBookingNoticeMinutes ?? 0);
  const ahead = Math.min(366, Math.max(0, restaurant.maxBookingDaysAhead ?? 366));

  for (let day = 0; day <= ahead; day++) {
    const date = addDays(now.dateStr, day);
    if (!isOpenOnDate(restaurant, date) || isWalkInOnlyOnDate(restaurant, date)) continue;
    let nextSlot: number | null = null;
    for (const period of getBookablePeriodsForDate(restaurant, date)) {
      const bounds = periodBounds(period);
      if (!bounds) continue;
      const earliest = Math.max(bounds.open, startMinute + notice + 1 - day * MINUTES_PER_DAY);
      const index = Math.max(0, Math.ceil((earliest - bounds.open) / interval));
      const slot = bounds.open + index * interval;
      if (slot <= bounds.latest && (nextSlot === null || slot < nextSlot)) {
        nextSlot = slot;
      }
    }
    if (nextSlot !== null) {
      return {
        date,
        time: formatTimeMinutes(nextSlot),
      };
    }
  }
  return null;
}

/** Suggested date of the next scheduled slot, or today if none exists in the book-ahead window. */
export function suggestDate(restaurant: HoursSource, timezone: string): string {
  return suggestNextBooking(restaurant, timezone)?.date ?? getNowInTimezone(timezone).dateStr;
}

/** Suggested start time, aligned with the suggested date rather than today's service hours. */
export function suggestTime(restaurant: HoursSource, timezone: string): string {
  return (
    suggestNextBooking(restaurant, timezone)?.time ??
    getPeriodsForDate(restaurant, suggestDate(restaurant, timezone))[0]?.open ??
    ""
  );
}
