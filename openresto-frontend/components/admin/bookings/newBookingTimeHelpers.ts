import type { RestaurantDto, ServicePeriodDto } from "@/api/restaurants";
import {
  formatTimeMinutes,
  MINUTES_PER_DAY,
  MS_PER_DAY,
  parseTimeMinutes,
} from "@/utils/clockTime";
import { isoDate } from "@/utils/formatters";
import { getPeriodsForDate, isWithinServiceWindow } from "@/utils/openingHours";

export function todayDate() {
  return isoDate(new Date());
}

/** Rounds `date` up to the next 15-minute boundary, advancing the calendar day across midnight. */
export function roundUpDateToQuarterHour(date: Date): Date {
  const next = new Date(date.getTime());
  const min = next.getMinutes();
  const nextMin = min < 15 ? 15 : min < 30 ? 30 : min < 45 ? 45 : 60;
  next.setMinutes(nextMin, 0, 0);
  return next;
}

/** Rounds `date` up to the next 15-minute boundary as "HH:mm". */
export function roundUpToQuarterHour(date: Date): string {
  const next = roundUpDateToQuarterHour(date);
  return `${next.getHours().toString().padStart(2, "0")}:${next.getMinutes().toString().padStart(2, "0")}`;
}

/** Next bookable quarter-hour from `now` within `openTime`–`closeTime`, or one hour after opening. */
export function nextSlotFrom(now: Date, openTime = "09:00", closeTime = "22:00"): string {
  const open = openTime || "09:00";
  const close = closeTime || "22:00";
  const candidate = roundUpToQuarterHour(now);
  if (!isWithinServiceWindow(open, close, candidate)) {
    const [openH] = open.split(":").map(Number);
    return `${((openH + 1) % 24).toString().padStart(2, "0")}:00`;
  }
  return candidate;
}

/**
 * Next bookable quarter-hour from `now` across a split day's periods. A single period keeps the
 * legacy `nextSlotFrom` fallback; several periods take the quarter-hour inside the current
 * period when one covers it, otherwise the next period opening (including an overnight tail).
 */
export function nextSlotFromPeriods(now: Date, periods: ServicePeriodDto[]): string {
  const valid = (periods ?? []).filter(
    (period) =>
      period.open &&
      period.close &&
      !Number.isNaN(parseTimeMinutes(period.open)) &&
      !Number.isNaN(parseTimeMinutes(period.close))
  );
  if (valid.length <= 1) {
    const period = valid[0];
    return nextSlotFrom(now, period?.open ?? undefined, period?.close ?? undefined);
  }

  const candidate = roundUpDateToQuarterHour(now);
  const candidateTime = `${candidate.getHours().toString().padStart(2, "0")}:${candidate.getMinutes().toString().padStart(2, "0")}`;
  const candidateDayOffset = Math.round(
    (new Date(candidate.getFullYear(), candidate.getMonth(), candidate.getDate()).getTime() -
      new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()) /
      MS_PER_DAY
  );
  const candidateMins = candidateDayOffset * MINUTES_PER_DAY + parseTimeMinutes(candidateTime);

  const ranges = valid
    .map((period) => {
      const open = parseTimeMinutes(period.open!);
      let close = parseTimeMinutes(period.close!);
      while (close <= open) close += MINUTES_PER_DAY;
      return { open, close };
    })
    .sort((a, b) => a.open - b.open);

  const covered = (minutes: number) =>
    ranges.some(
      ({ open, close }) =>
        (minutes >= open && minutes < close) ||
        (minutes + MINUTES_PER_DAY >= open && minutes + MINUTES_PER_DAY < close)
    );
  if (covered(candidateMins)) return candidateTime;

  const nextOpen = ranges.find(({ open }) => open > candidateMins)?.open;
  if (nextOpen !== undefined) return formatTimeMinutes(nextOpen);
  return formatTimeMinutes(ranges[0].open + 60);
}

export function pastTimeCutoffMinutes(serviceDate: string, now: Date): number | undefined {
  const [y, m, d] = serviceDate.split("-").map(Number);
  if (!y || !m || !d) return undefined;
  const todayUtc = Date.UTC(now.getFullYear(), now.getMonth(), now.getDate());
  const serviceUtc = Date.UTC(y, m - 1, d);
  const dayDiff = Math.round((todayUtc - serviceUtc) / MS_PER_DAY);
  const cutoff = dayDiff * MINUTES_PER_DAY + now.getHours() * 60 + now.getMinutes();
  return cutoff > 0 ? cutoff : undefined;
}

export function initialTimeForDate(
  restaurant: Partial<RestaurantDto>,
  targetDate: string,
  now = new Date()
): string {
  const periods = getPeriodsForDate(restaurant, targetDate);
  if (targetDate < isoDate(now)) return periods[0]?.open || "12:00";
  return nextSlotFromPeriods(now, periods);
}
