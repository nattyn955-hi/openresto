import { DateExceptionDto, DayHoursDto, ServicePeriodDto } from "@/api/restaurants";
import { formatTimeMinutes, MINUTES_PER_DAY, parseTimeMinutes } from "@/utils/clockTime";
import { getDateException } from "@/utils/dateExceptions";
import { getActiveLocale } from "@/utils/locale";
import { getRestaurantDate, getRestaurantNow, parseDayOfWeek } from "@/utils/restaurantTime";

/**
 * Shared helpers for per-day opening hours. The API returns `openHours` as a
 * resolved 7-entry list (ISO day 1=Monday … 7=Sunday); anywhere it is missing
 * (older payloads, partial objects) we fall back to the restaurant-wide
 * openTime/closeTime pair.
 */

export interface HoursSource {
  openTime?: string | null;
  closeTime?: string | null;
  openHours?: DayHoursDto[] | null;
  openDays?: string | null;
  lastBookingTime?: string | null;
  dateExceptions?: DateExceptionDto[] | null;
}

const DEFAULT_OPEN = "09:00";
const DEFAULT_CLOSE = "22:00";

const START_OF_DAY = "00:00";
const END_OF_DAY = "23:45";

export function getHoursForDay(
  restaurant: HoursSource,
  isoDay: number
): { open: string; close: string } {
  const [first] = getPeriodsForDay(restaurant, isoDay);
  return {
    open: first.open ?? restaurant.openTime ?? DEFAULT_OPEN,
    close: first.close ?? restaurant.closeTime ?? DEFAULT_CLOSE,
  };
}

/**
 * All opening periods for an ISO day: the day's `periods` when it is split, otherwise a single
 * period built from the day's legacy `open`/`close`/`lastBooking` (or the restaurant-wide
 * `openTime`/`closeTime` when the day has no entry). Each period carries its own
 * last-booking cutoff.
 *
 * Mirrors `OpeningHours.GetPeriodsForDay` on the server.
 */
export function getPeriodsForDay(restaurant: HoursSource, isoDay: number): ServicePeriodDto[] {
  const entry = restaurant.openHours?.find((h) => h.day === isoDay);
  if (entry?.periods && entry.periods.length > 0) {
    return entry.periods.map((p) => ({
      open: p.open ?? "",
      close: p.close ?? "",
      lastBooking: p.lastBooking ?? null,
    }));
  }
  return [
    {
      open: entry?.open ?? restaurant.openTime ?? DEFAULT_OPEN,
      close: entry?.close ?? restaurant.closeTime ?? DEFAULT_CLOSE,
      lastBooking: entry?.lastBooking ?? null,
    },
  ];
}

/**
 * The latest start a guest may book online on `isoDay`: the day's own `lastBooking` when the
 * resolved week carries one, else the restaurant-wide `lastBookingTime`, else null, which means
 * bookings run up to closing time. Mirrors `OpeningHours.GetLastBookingForDay` on the server.
 *
 * On a split day this is the first period's cutoff for legacy clients; use `getPeriodsForDay`
 * for every period's cutoff.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins the day's own value
 * over the restaurant-wide one, and null when neither is set.
 */
export function getLastBookingForDay(restaurant: HoursSource, isoDay: number): string | null {
  return getPeriodsForDay(restaurant, isoDay)[0].lastBooking || restaurant.lastBookingTime || null;
}

/**
 * The last booking time on a calendar date: a special-hours date carries only its own (null
 * meaning up to its close, since the weekly value was set for different hours); every other
 * date follows its weekday. Mirrors `ServiceWindowHelper.ScheduleFor` on the server.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins that a special-hours
 * date without a cutoff drops the weekly one.
 */
export function getLastBookingForDate(restaurant: HoursSource, date: string): string | null {
  const exception = getDateException(restaurant, date);
  if (exception?.type === "specialHours") {
    return getPeriodsForDate(restaurant, date)[0].lastBooking || null;
  }
  return getLastBookingForDay(restaurant, getIsoDayFromDateString(date));
}

/**
 * A date's periods with the legacy restaurant-wide last-booking fallback applied only when the
 * date has a single period. Split days keep each period's own cutoff, the way the server reads
 * them; `lastBooking: null` means that period runs up to its closing time.
 */
export function getBookablePeriodsForDate(
  restaurant: HoursSource,
  date: string
): ServicePeriodDto[] {
  const periods = getPeriodsForDate(restaurant, date);
  if (periods.length !== 1) return periods;
  return [
    {
      ...periods[0],
      lastBooking: periods[0].lastBooking || getLastBookingForDate(restaurant, date),
    },
  ];
}

/**
 * Whether `time` is a moment a service running `open` to `close` is serving: opening inclusive,
 * closing exclusive, the two equal meaning all day, and a close before the open wrapping past
 * midnight. The server's `ServiceWindowHelper.CoversTimeOfDay`, mirrored so the form can state
 * why a save is withheld before the round-trip.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins the closing time as
 * outside and the wrap of an overnight window.
 */
export function isWithinServiceWindow(open: string, close: string, time: string): boolean {
  const o = parseTimeMinutes(open);
  const c = parseTimeMinutes(close);
  const t = parseTimeMinutes(time);
  if (o === c) return true;
  return c < o ? t >= o || t < c : t >= o && t < c;
}

export function isWithinAnyPeriod(periods: ServicePeriodDto[], time: string): boolean {
  return periods.some(
    (period) =>
      period.open && period.close && isWithinServiceWindow(period.open, period.close, time)
  );
}

/**
 * Whether `time` falls inside any period on its service day, allowing the closing time itself so
 * pickers can offer the same inclusive upper bound a single-period picker does. Each period's
 * last-booking cutoff caps its own window; after-midnight times are measured from the period's
 * opening rather than the landing date's midnight.
 */
export function isTimeInServicePeriods(periods: ServicePeriodDto[], time: string): boolean {
  const t = parseTimeMinutes(time);
  if (Number.isNaN(t)) return false;
  return periods.some((period) => {
    if (!period.open || !period.close) return false;
    const open = parseTimeMinutes(period.open);
    const close = parseTimeMinutes(period.close);
    if (Number.isNaN(open) || Number.isNaN(close)) return false;
    const rel = (t - open + MINUTES_PER_DAY) % MINUTES_PER_DAY;
    const span =
      open === close
        ? MINUTES_PER_DAY
        : close <= open
          ? close + MINUTES_PER_DAY - open
          : close - open;
    if (rel > span) return false;
    if (period.lastBooking) {
      const lastBooking = parseTimeMinutes(period.lastBooking);
      if (!Number.isNaN(lastBooking)) {
        const cutoff = (lastBooking - open + MINUTES_PER_DAY) % MINUTES_PER_DAY;
        if (cutoff <= span && rel > cutoff) return false;
      }
    }
    return true;
  });
}

const timesBetween = (from: number, to: number): string[] => {
  const times: string[] = [];
  for (let m = from; m <= to; m += 15) {
    times.push(formatTimeMinutes(m));
  }
  return times;
};

/**
 * Every quarter-hour a last booking time may be set to for a service running `open` to `close`:
 * from the opening up to a quarter before close, running on past midnight when the window does.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins that the closing time
 * itself is never offered and that an overnight window continues into the next morning.
 */
export function lastBookingOptions(open: string, close: string): string[] {
  const o = parseTimeMinutes(open);
  const c = parseTimeMinutes(close);
  if (o === c) return timesBetween(0, parseTimeMinutes(END_OF_DAY));
  if (c > o) return timesBetween(o, c - 15);
  return [...timesBetween(o, parseTimeMinutes(END_OF_DAY)), ...timesBetween(0, c - 15)];
}

/**
 * The bounds a booking time picker runs between for one service's hours. Equal open and close
 * times denote a 24-hour service (expanded to all 96 quarter-hours); a close before the open
 * runs past midnight and is preserved so `TimePicker` wraps through 00:00 into the closing hour.
 * A valid `lastBooking` inside the service window caps `max`, whether before or after midnight.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins overnight bounds,
 * before- and after-midnight last-booking caps, and 24-hour expansion.
 */
export function bookingTimePickerBounds(hours: {
  open: string;
  close: string;
  lastBooking: string | null;
}): { min: string; max: string } {
  const open = hours.open || DEFAULT_OPEN;
  const close = hours.close || DEFAULT_CLOSE;
  if (hours.lastBooking && isWithinServiceWindow(open, close, hours.lastBooking)) {
    return { min: open, max: hours.lastBooking };
  }
  if (open === close) {
    return { min: START_OF_DAY, max: END_OF_DAY };
  }
  return { min: open, max: close };
}

/**
 * The outer bounds a single min/max picker runs between for a split day: from the earliest
 * opening to the latest effective closing or last-booking cutoff, on the service-day timeline
 * (so an overnight last period still wraps past midnight). A single period keeps the legacy
 * bounds above unchanged.
 */
export function bookingTimePickerBoundsForPeriods(periods: ServicePeriodDto[]): {
  min: string;
  max: string;
} {
  const valid = periods.flatMap((period) => {
    if (!period.open || !period.close) return [];
    const open = parseTimeMinutes(period.open);
    const close = parseTimeMinutes(period.close);
    if (Number.isNaN(open) || Number.isNaN(close)) return [];
    return [{ period, open, close }];
  });
  if (valid.length === 0) {
    return bookingTimePickerBounds({ open: DEFAULT_OPEN, close: DEFAULT_CLOSE, lastBooking: null });
  }
  if (valid.length === 1) {
    return bookingTimePickerBounds({
      open: valid[0].period.open!,
      close: valid[0].period.close!,
      lastBooking: valid[0].period.lastBooking ?? null,
    });
  }
  if (valid.some(({ open, close }) => open === close)) {
    return { min: START_OF_DAY, max: END_OF_DAY };
  }
  valid.sort((a, b) => a.open - b.open);
  const anchor = valid[0].open;
  let maxAbs = anchor;
  for (const { period, open, close } of valid) {
    let openAbs = open;
    while (openAbs < anchor) openAbs += MINUTES_PER_DAY;
    let closeAbs = close;
    while (closeAbs <= openAbs) closeAbs += MINUTES_PER_DAY;
    let effectiveEnd = closeAbs;
    if (period.lastBooking) {
      const lastBookingRaw = parseTimeMinutes(period.lastBooking);
      if (!Number.isNaN(lastBookingRaw)) {
        let cutoffAbs = lastBookingRaw;
        while (cutoffAbs < openAbs) cutoffAbs += MINUTES_PER_DAY;
        if (cutoffAbs < closeAbs) effectiveEnd = cutoffAbs;
      }
    }
    if (effectiveEnd > maxAbs) maxAbs = effectiveEnd;
  }
  if (maxAbs - anchor >= MINUTES_PER_DAY) {
    return { min: START_OF_DAY, max: END_OF_DAY };
  }
  return { min: formatTimeMinutes(anchor), max: formatTimeMinutes(maxAbs) };
}

/**
 * Minutes since `00:00` on the service's opening date for a slot at `time`.
 *
 * Slots earlier on the clock than `serviceStartTime` are shifted by 24 hours
 * to the next calendar day.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins that an after-midnight
 * slot is ordered after 23:45 rather than before opening.
 */
export function bookingSlotToServiceDayMinutes(time: string, serviceStartTime: string): number {
  const slotMins = parseTimeMinutes(time);
  const startMins = parseTimeMinutes(serviceStartTime);
  return slotMins < startMins ? slotMins + MINUTES_PER_DAY : slotMins;
}

export function getIsoDayFromDateString(date: string): number {
  const [y, m, d] = date.split("-").map(Number);
  const jsDay = new Date(y, (m || 1) - 1, d || 1).getDay();
  return jsDay === 0 ? 7 : jsDay;
}

/**
 * The hours on a calendar date: a special-hours date's own, otherwise its weekday's.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins that special hours
 * replace the weekday's and that the next day falls back to the week.
 */
export function getHoursForDate(
  restaurant: HoursSource,
  date: string
): { open: string; close: string } {
  const exception = getDateException(restaurant, date);
  if (exception?.type === "specialHours") {
    const [first] = getPeriodsForDate(restaurant, date);
    if (first.open && first.close) return { open: first.open, close: first.close };
  }
  return getHoursForDay(restaurant, getIsoDayFromDateString(date));
}

export function getPeriodsForDate(restaurant: HoursSource, date: string): ServicePeriodDto[] {
  const exception = getDateException(restaurant, date);
  if (exception?.type === "specialHours") {
    if (exception.periods && exception.periods.length > 0) {
      return exception.periods.map((p) => ({
        open: p.open ?? "",
        close: p.close ?? "",
        lastBooking: p.lastBooking ?? null,
      }));
    }
    if (exception.open && exception.close) {
      return [
        {
          open: exception.open,
          close: exception.close,
          lastBooking: exception.lastBooking ?? null,
        },
      ];
    }
  }
  return getPeriodsForDay(restaurant, getIsoDayFromDateString(date));
}

/**
 * Whether the location runs a service on a calendar date: a closed date is shut whatever the
 * week says, a special-hours date is open whatever the week says, and any other date follows
 * the weekly open days. The guest surface asks this instead of `openDays.includes(isoDay)`
 * wherever a specific date is in hand, so a bank holiday reads as closed before the server has
 * to say so.
 *
 * `openDays` is taken from the caller when it has already resolved the week, because the two
 * parsers in this codebase disagree on the empty string (see {@link getNextOpening}); left out,
 * the week is read the way the server reads it: day names and numbers alike, and an empty list
 * meaning every day.
 *
 * @see [openingHours.test.ts](../tests/utils/openingHours.test.ts) — pins a closed date on an
 * open weekday and special hours on a closed weekday.
 */
export function isOpenOnDate(restaurant: HoursSource, date: string, openDays?: number[]): boolean {
  const exception = getDateException(restaurant, date);
  if (exception?.type === "closed") return false;
  if (exception?.type === "specialHours") return true;
  const isoDay = getIsoDayFromDateString(date);
  if (openDays) return openDays.includes(isoDay);
  const week = weeklyOpenDays(restaurant.openDays);
  return week.length === 0 || week.includes(isoDay);
}

/**
 * Whether the location is serving right now, judged in its own timezone the way the server's
 * `IsServingAt` judges it: today's service, or yesterday's if it runs past midnight. Equal open
 * and close times mean all day. Each day is read as a date, so date exceptions apply.
 */
export function isOpenNow(restaurant: HoursSource & { timezone?: string | null }): boolean {
  const timezone = restaurant.timezone || "UTC";
  const { totalMins } = getRestaurantNow(timezone);
  const today = getRestaurantDate(timezone);
  const todayPeriods = getPeriodsForDate(restaurant, today).map((period) => ({
    open: parseTimeMinutes(period.open ?? ""),
    close: parseTimeMinutes(period.close ?? ""),
  }));
  if (todayPeriods.some(({ open, close }) => isNaN(open) || isNaN(close))) return true;
  if (isOpenOnDate(restaurant, today)) {
    for (const { open, close } of todayPeriods) {
      if (open === close) return true;
      // Today's pre-midnight service; an overnight tail is checked against yesterday below.
      if (close < open ? totalMins >= open : totalMins >= open && totalMins < close) return true;
    }
  }

  const yesterday = new Date(`${today}T00:00:00Z`);
  yesterday.setUTCDate(yesterday.getUTCDate() - 1);
  const prev = yesterday.toISOString().slice(0, 10);
  if (!isOpenOnDate(restaurant, prev)) return false;
  return getPeriodsForDate(restaurant, prev).some((period) => {
    const open = parseTimeMinutes(period.open ?? "");
    const close = parseTimeMinutes(period.close ?? "");
    if (isNaN(open) || isNaN(close)) return false;
    return close < open && totalMins < close;
  });
}

/** The weekly open days as the server reads them: names or numbers, anything else dropped. */
function weeklyOpenDays(openDays?: string | null): number[] {
  return (openDays ?? "")
    .split(",")
    .map((d) => parseDayOfWeek(d.trim()))
    .filter((d) => d > 0);
}

export function parseOpenDays(openDays?: string | null): number[] {
  if (!openDays) return [1, 2, 3, 4, 5, 6, 7];
  const days = openDays
    .split(",")
    .map((d) => parseInt(d.trim(), 10))
    .filter((d) => d >= 1 && d <= 7);
  return days.length > 0 ? days : [1, 2, 3, 4, 5, 6, 7];
}

export function hasCustomHours(restaurant: HoursSource): boolean {
  const hours = restaurant.openHours;
  if (!hours || hours.length === 0) return false;
  return (
    hours.some((h) => h.periods != null && h.periods.length > 0) ||
    hours.some(
      (h) =>
        h.open !== hours[0].open ||
        h.close !== hours[0].close ||
        (h.lastBooking ?? null) !== (hours[0].lastBooking ?? null)
    )
  );
}

export function isoDayShortName(isoDay: number): string {
  if (!Number.isInteger(isoDay) || isoDay < 1 || isoDay > 7) return "";
  return new Intl.DateTimeFormat(getActiveLocale() ?? "en", {
    weekday: "short",
    timeZone: "UTC",
  }).format(new Date(Date.UTC(2026, 0, 4 + isoDay)));
}

/**
 * The next day the location opens, searching forward from (and excluding) `fromIsoDay`.
 * Returns null when the location is closed every day.
 *
 * `openDays` is passed in rather than parsed from the restaurant because the two parsers
 * in this codebase disagree on the empty string — {@link parseOpenDays} reads it as
 * "every day", `getOpenDaysList` as "no days". Taking the caller's already-resolved list
 * guarantees this answer agrees with whatever decided the location was closed.
 */
export function getNextOpening(
  restaurant: HoursSource,
  fromIsoDay: number,
  openDays: number[]
): { isoDay: number; open: string } | null {
  for (let step = 1; step <= 7; step++) {
    const isoDay = ((fromIsoDay - 1 + step) % 7) + 1;
    if (openDays.includes(isoDay)) {
      return { isoDay, open: getHoursForDay(restaurant, isoDay).open };
    }
  }
  return null;
}

/**
 * Short human summary of a restaurant's hours: the single range when uniform,
 * or the hours for the requested day plus a "varies" hint otherwise.
 */
export function summarizeHours(restaurant: HoursSource, isoDay?: number): string {
  if (!hasCustomHours(restaurant)) {
    const { open, close } = getHoursForDay(restaurant, 1);
    return `${open}–${close}`;
  }
  if (isoDay) {
    const { open, close } = getHoursForDay(restaurant, isoDay);
    return `${open}–${close} today`;
  }
  return "Varies by day";
}
