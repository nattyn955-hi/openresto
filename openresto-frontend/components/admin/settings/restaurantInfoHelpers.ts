import type { TFunction } from "i18next";
import type {
  BookingRefFormat,
  DayHoursDto,
  RestaurantDto,
  ServicePeriodDto,
  TurnTimeDto,
} from "@/api/restaurants";
import type { SelectOption } from "@/components/common/Select";
import { formatTimeMinutes, MINUTES_PER_DAY, parseTimeMinutes } from "@/utils/clockTime";
import {
  getHoursForDay,
  getLastBookingForDay,
  getPeriodsForDay,
  isWithinServiceWindow,
} from "@/utils/openingHours";
import { hasDuplicateTurnTimes } from "@/utils/turnTimes";
import { isValidEmail, isValidUrl, WEB_SCHEMES } from "@/utils/validation";
import type { DayHoursState } from "./OpeningHoursSection";

export const TIMEZONES = [
  "UTC",
  "Europe/London",
  "Europe/Paris",
  "Europe/Berlin",
  "Europe/Madrid",
  "Europe/Rome",
  "Europe/Amsterdam",
  "Europe/Brussels",
  "Europe/Zurich",
  "Europe/Vienna",
  "Europe/Warsaw",
  "Europe/Prague",
  "Europe/Budapest",
  "Europe/Athens",
  "Europe/Helsinki",
  "Europe/Stockholm",
  "Europe/Oslo",
  "Europe/Dublin",
  "Europe/Lisbon",
  "Europe/Moscow",
  "Europe/Istanbul",
  "America/New_York",
  "America/Chicago",
  "America/Denver",
  "America/Los_Angeles",
  "America/Toronto",
  "America/Vancouver",
  "America/Mexico_City",
  "America/Sao_Paulo",
  "America/Buenos_Aires",
  "America/Bogota",
  "Asia/Tokyo",
  "Asia/Shanghai",
  "Asia/Hong_Kong",
  "Asia/Singapore",
  "Asia/Seoul",
  "Asia/Kolkata",
  "Asia/Dubai",
  "Asia/Bangkok",
  "Asia/Jakarta",
  "Asia/Kuala_Lumpur",
  "Asia/Manila",
  "Asia/Taipei",
  "Australia/Sydney",
  "Australia/Melbourne",
  "Australia/Perth",
  "Australia/Brisbane",
  "Pacific/Auckland",
  "Africa/Johannesburg",
  "Africa/Cairo",
  "Africa/Lagos",
  "Africa/Nairobi",
];

export const TIMEZONE_OPTIONS: SelectOption[] = TIMEZONES.map((tz) => ({
  value: tz,
  label: tz.replace(/_/g, " "),
}));

export function formatDurationLabel(minutes: number): string {
  const hours = Math.floor(minutes / 60);
  const remainder = minutes % 60;
  if (hours === 0) return `${remainder}m`;
  if (remainder === 0) return `${hours}h`;
  return `${hours}h ${remainder}m`;
}

// Must match the server-side allow-list (BookingDuration.AllowedMinutes).
export const DURATION_OPTIONS: SelectOption[] = [
  30, 45, 60, 90, 120, 150, 180, 240, 300, 360, 420, 480,
].map((minutes) => ({ value: minutes, label: formatDurationLabel(minutes) }));

// Allowed start-time intervals — must match the server-side allow-list
// (RestaurantManagementService._allowedBookingSlotIntervalsMinutes). Kept small so
// availability slot generation can't be sent into a degenerate spin.
export const SLOT_INTERVAL_OPTIONS: SelectOption[] = [15, 30, 60].map((minutes) => ({
  value: minutes,
  label: formatDurationLabel(minutes),
}));

// Max spare-seats options for MaxTableOversizeSeats. The API models "unrestricted" as null,
// which a Select option value can't hold, so it travels through the picker as this sentinel.
// The cap rejects a table when (table.seats - partySize) exceeds the selection.
export const OVERSIZE_OFF = "off";

/**
 * `value` is the `MaxTableOversizeSeats` wire value (or the `OVERSIZE_OFF` sentinel for the
 * server's null) — only `label` localizes.
 * @see [RestaurantInfoForm.test.tsx](../../../tests/components/admin/settings/RestaurantInfoForm.test.tsx)
 * — pins the singular "+1 seat" against the plural "+2 seats".
 */
export function getOversizeOptions(t: TFunction): SelectOption[] {
  return [
    { value: OVERSIZE_OFF, label: t("admin.settings.restaurantInfo.oversizeOff") },
    ...[0, 1, 2, 3, 4, 5, 6, 7, 8].map((seats) => ({
      value: seats,
      label: t("admin.settings.restaurantInfo.oversizeSeats", { count: seats }),
    })),
  ];
}

/** `GuestsChooseTable` as a dropdown: the Select only carries strings and numbers. */
export const GUESTS_CHOOSE_TABLE = "table";
export const GUESTS_CHOOSE_SECTION = "section";

export function getGuestsChooseOptions(t: TFunction): SelectOption[] {
  return [
    { value: GUESTS_CHOOSE_TABLE, label: t("admin.settings.restaurantInfo.guestsChooseTable") },
    { value: GUESTS_CHOOSE_SECTION, label: t("admin.settings.restaurantInfo.guestsChooseSection") },
  ];
}

// Booking reference formats — values must match the backend BookingRefFormat member names,
// which is what the API accepts and returns.
export function getBookingRefFormatOptions(
  t: TFunction
): { value: BookingRefFormat; label: string }[] {
  return [
    { value: "AlphaNumeric", label: t("admin.settings.restaurantInfo.refFormatWords") },
    { value: "Numeric", label: t("admin.settings.restaurantInfo.refFormatNumbers") },
  ];
}

// Mirrors the backend ContactLimits caps so the admin sees the ceiling before the round-trip.
export const MAX_PHONE_LENGTH = 32;
export const MAX_EMAIL_LENGTH = 254;

// Mirrors the backend MediaController._maxMenuBytes cap. A file picker pre-check keeps the
// UX instantaneous for oversize uploads instead of waiting on the server's 400 response.
export const MAX_MENU_BYTES = 10 * 1024 * 1024;

// A MenuUrl pointing at this instance's own /media/menu-<id>.pdf path means it's a file
// the admin uploaded through OpenResto (vs. an external link they pasted). Used to decide
// which affordance to show: "Remove uploaded file" for served files, or the link input only.
export const isServedMenuFile = (url: string | null | undefined): boolean =>
  !!url && /^\/media\/menu-\d+\.pdf(\?|$)/.test(url);

// The server's bounds for the online booking limits (BookingLimitsHelper / BookingLimits), so
// a value it would refuse is named in the footer before the round-trip.
export const MAX_HORIZON_DAYS = 365;
export const MAX_NOTICE_MINUTES = 7 * 24 * 60;
export const MAX_PARTY_SIZE = 50;

/** A whole number typed into an optional limit field, null for blank, NaN for anything else. */
export function optionalInt(text: string): number | null {
  const trimmed = text.trim();
  if (trimmed === "") return null;
  return /^\d+$/.test(trimmed) ? Number(trimmed) : Number.NaN;
}

export const limitText = (value: number | null | undefined) => (value == null ? "" : String(value));

export type WeekHours = Record<number, DayHoursState>;

export function clonePeriod(period: ServicePeriodDto): ServicePeriodDto {
  return {
    open: period.open ?? "",
    close: period.close ?? "",
    lastBooking: period.lastBooking ?? null,
  };
}

/** The day's periods in canonical order; a day with no `periods` array is one legacy window. */
export function dayPeriodsFromState(hours: DayHoursState): ServicePeriodDto[] {
  if (hours.periods && hours.periods.length > 0) {
    return hours.periods.map(clonePeriod);
  }
  return [{ open: hours.open, close: hours.close, lastBooking: hours.lastBooking }];
}

export function sortServicePeriods(periods: ServicePeriodDto[]): ServicePeriodDto[] {
  return periods
    .map((period, index) => ({
      period: clonePeriod(period),
      index,
      key: parseTimeMinutes(period.open ?? ""),
    }))
    .sort((a, b) => {
      const aValid = !Number.isNaN(a.key);
      const bValid = !Number.isNaN(b.key);
      if (aValid !== bValid) return aValid ? -1 : 1;
      if (aValid && a.key !== b.key) return a.key - b.key;
      return a.index - b.index;
    })
    .map(({ period }) => period);
}

/**
 * Writes sorted periods back into a day while keeping the legacy mirror fields equal to the
 * first period. The server reads only `periods` for a split day, but the form controls and
 * validation also read the mirror, so the two must never disagree.
 */
export function dayHoursWithPeriods(
  current: DayHoursState,
  periods: ServicePeriodDto[]
): DayHoursState {
  if (periods.length === 0) return current;
  const sorted = sortServicePeriods(periods);
  const first = sorted[0];
  return {
    open: first.open ?? "",
    close: first.close ?? "",
    lastBooking: first.lastBooking ?? null,
    periods: sorted,
  };
}

function isClockTime(value: string | null | undefined): boolean {
  if (!value || !/^\d{1,2}:\d{2}$/.test(value)) return false;
  const [hour, minute] = value.split(":").map(Number);
  return hour >= 0 && hour <= 23 && minute >= 0 && minute <= 59;
}

function isValidLastBooking(period: ServicePeriodDto): boolean {
  if (!period.lastBooking) return true;
  return (
    isClockTime(period.lastBooking) &&
    isClockTime(period.open) &&
    isClockTime(period.close) &&
    isWithinServiceWindow(period.open!, period.close!, period.lastBooking)
  );
}

/** Mirrors `ServicePeriodsHelper.Normalize`: valid, sorted and non-overlapping within one day. */
export function isValidDayPeriods(periods: ServicePeriodDto[]): boolean {
  if (periods.length === 0) return false;
  if (
    periods.some(
      (period) =>
        !isClockTime(period.open) || !isClockTime(period.close) || !isValidLastBooking(period)
    )
  ) {
    return false;
  }

  const sorted = sortServicePeriods(periods);
  const mins = sorted.map((period) => ({
    open: parseTimeMinutes(period.open!),
    close: parseTimeMinutes(period.close!),
  }));
  if (mins.length > 1) {
    if (mins.some(({ open, close }) => open === close)) return false;
    if (mins.slice(0, -1).some(({ open, close }) => close < open)) return false;
    for (let i = 1; i < mins.length; i++) {
      if (mins[i].open < mins[i - 1].close) return false;
    }
  }
  return true;
}

/**
 * Mirrors `ServicePeriodsHelper.ValidateNoCrossDayOverlap`: two weeks of intervals so an
 * overnight Sunday service can meet Monday, with closed weekdays skipped.
 */
export function hasNoCrossDayOverlap(
  week: Record<number, ServicePeriodDto[]>,
  openDays: number[]
): boolean {
  const activeDays = openDays.length > 0 ? new Set(openDays) : new Set([1, 2, 3, 4, 5, 6, 7]);
  const intervals: { start: number; end: number }[] = [];
  for (let offset = 0; offset < 14; offset++) {
    const day = (offset % 7) + 1;
    if (!activeDays.has(day)) continue;
    for (const period of week[day] ?? []) {
      if (!isClockTime(period.open) || !isClockTime(period.close)) return false;
      const open = parseTimeMinutes(period.open!);
      const close = parseTimeMinutes(period.close!);
      const duration = close > open ? close - open : MINUTES_PER_DAY - open + close;
      intervals.push({
        start: offset * MINUTES_PER_DAY + open,
        end: offset * MINUTES_PER_DAY + open + duration,
      });
    }
  }
  intervals.sort((a, b) => a.start - b.start);
  for (let i = 1; i < intervals.length; i++) {
    if (intervals[i].start < intervals[i - 1].end) return false;
  }
  return true;
}

export function areOpeningHoursValid(
  customHours: boolean,
  weekHours: WeekHours,
  openDays: number[],
  uniform: DayHoursState
): boolean {
  const week: Record<number, ServicePeriodDto[]> = {};
  for (let day = 1; day <= 7; day++) {
    const periods = customHours
      ? dayPeriodsFromState(weekHours[day] ?? uniform)
      : [{ open: uniform.open, close: uniform.close, lastBooking: uniform.lastBooking }];
    if (!isValidDayPeriods(periods)) return false;
    week[day] = sortServicePeriods(periods);
  }
  return hasNoCrossDayOverlap(week, openDays);
}

function periodSpan(period: ServicePeriodDto): { start: number; end: number } | null {
  if (!isClockTime(period.open) || !isClockTime(period.close)) return null;
  const start = parseTimeMinutes(period.open!);
  const close = parseTimeMinutes(period.close!);
  return { start, end: close > start ? close : close + MINUTES_PER_DAY };
}

function withValidLastBooking(
  original: ServicePeriodDto,
  target: ServicePeriodDto
): ServicePeriodDto {
  if (
    original.lastBooking &&
    target.open &&
    target.close &&
    isWithinServiceWindow(target.open, target.close, original.lastBooking)
  ) {
    return { ...target, lastBooking: original.lastBooking };
  }
  return { ...target, lastBooking: null };
}

function splitPeriod(period: ServicePeriodDto): [ServicePeriodDto, ServicePeriodDto] | null {
  const span = periodSpan(period);
  if (!span) return null;
  const { start, end } = span;
  const open = parseTimeMinutes(period.open!);
  const close = parseTimeMinutes(period.close!);

  if (open === close) {
    const splitAt = open === 0 ? MINUTES_PER_DAY / 2 : 0;
    const first: ServicePeriodDto = {
      open: period.open!,
      close: formatTimeMinutes(splitAt),
      lastBooking: null,
    };
    const second: ServicePeriodDto = {
      open: formatTimeMinutes(splitAt),
      close: period.close!,
      lastBooking: null,
    };
    return [withValidLastBooking(period, first), withValidLastBooking(period, second)];
  }

  if (close <= open) return null;
  const length = end - start;
  let firstClose: number;
  let secondOpen: number;
  if (open < 14 * 60 + 30 && close > 17 * 60 + 30) {
    firstClose = 14 * 60 + 30;
    secondOpen = 17 * 60 + 30;
  } else {
    const gap = length >= 180 ? 60 : length >= 90 ? 30 : 0;
    const usable = length - gap;
    if (usable < 30) return null;
    const half = Math.floor(usable / 2 / 15) * 15;
    if (half < 15 || usable - half < 15) return null;
    firstClose = start + half;
    secondOpen = firstClose + gap;
    if (secondOpen >= end) return null;
  }
  const first: ServicePeriodDto = {
    open: period.open!,
    close: formatTimeMinutes(firstClose),
    lastBooking: null,
  };
  const second: ServicePeriodDto = {
    open: formatTimeMinutes(secondOpen),
    close: period.close!,
    lastBooking: null,
  };
  return [withValidLastBooking(period, first), withValidLastBooking(period, second)];
}

function periodOccupiedWithinDay(period: ServicePeriodDto): [number, number] | null {
  if (!isClockTime(period.open) || !isClockTime(period.close)) return null;
  const open = parseTimeMinutes(period.open!);
  const close = parseTimeMinutes(period.close!);
  if (open === close) return [0, MINUTES_PER_DAY];
  if (close > open) return [open, close];
  return null;
}

function newPeriodInFreeGap(periods: ServicePeriodDto[]): ServicePeriodDto | null {
  const occupied = periods
    .map(periodOccupiedWithinDay)
    .filter((slot): slot is [number, number] => slot !== null);
  for (const period of periods) {
    if (!isClockTime(period.open) || !isClockTime(period.close)) continue;
    const open = parseTimeMinutes(period.open!);
    const close = parseTimeMinutes(period.close!);
    if (close < open) occupied.push([0, close], [open, MINUTES_PER_DAY]);
  }
  occupied.sort((a, b) => a[0] - b[0]);
  let cursor = 0;
  let best: { start: number; end: number } | null = null;
  for (const [start, end] of occupied) {
    if (start > cursor && (!best || start - cursor > best.end - best.start)) {
      best = { start: cursor, end: start };
    }
    cursor = Math.max(cursor, end);
  }
  if (cursor < MINUTES_PER_DAY && (!best || MINUTES_PER_DAY - cursor > best.end - best.start)) {
    best = { start: cursor, end: MINUTES_PER_DAY };
  }
  if (!best || best.end - best.start < 30) return null;
  const gap = best.end - best.start;
  const duration = Math.min(180, Math.floor(gap / 2 / 15) * 15);
  if (duration < 15) return null;
  const offset = Math.floor((gap - duration) / 2 / 15) * 15;
  const open = best.start + offset;
  const close = open + duration;
  if (close > MINUTES_PER_DAY) return null;
  return {
    open: formatTimeMinutes(open),
    close: formatTimeMinutes(close),
    lastBooking: null,
  };
}

export function addPeriodToDay(hours: DayHoursState): DayHoursState {
  const periods = dayPeriodsFromState(hours);
  for (let index = periods.length - 1; index >= 0; index--) {
    const split = splitPeriod(periods[index]);
    if (!split) continue;
    const next = [...periods.slice(0, index), ...split, ...periods.slice(index + 1)];
    if (isValidDayPeriods(next)) return dayHoursWithPeriods(hours, next);
  }
  const added = newPeriodInFreeGap(periods);
  if (!added) return hours;
  const next = [...periods, added];
  return isValidDayPeriods(next) ? dayHoursWithPeriods(hours, next) : hours;
}

export function setDayPeriodAt(
  current: DayHoursState,
  index: number,
  patch: Partial<DayHoursState>
): DayHoursState {
  const periods = dayPeriodsFromState(current);
  const existing = periods[index];
  if (!existing) return current;
  periods[index] = {
    ...existing,
    ...(patch.open !== undefined ? { open: patch.open } : {}),
    ...(patch.close !== undefined ? { close: patch.close } : {}),
    ...(patch.lastBooking !== undefined ? { lastBooking: patch.lastBooking } : {}),
  };
  return dayHoursWithPeriods(current, periods);
}

export function removePeriodFromDay(current: DayHoursState, index: number): DayHoursState {
  const periods = dayPeriodsFromState(current);
  if (periods.length <= 1 || index < 0 || index >= periods.length) return current;
  return dayHoursWithPeriods(
    current,
    periods.filter((_, periodIndex) => periodIndex !== index)
  );
}

export function initialWeekHours(restaurant: RestaurantDto): WeekHours {
  const week: WeekHours = {};
  for (let day = 1; day <= 7; day++) {
    const entry = restaurant.openHours?.find((h) => h.day === day);
    const sourcePeriods = entry?.periods && entry.periods.length > 0 ? entry.periods : null;
    const periods = getPeriodsForDay(restaurant, day);
    week[day] = {
      ...getHoursForDay(restaurant, day),
      lastBooking: sourcePeriods
        ? (periods[0].lastBooking ?? null)
        : getLastBookingForDay(restaurant, day),
      ...(sourcePeriods ? { periods: periods.map(clonePeriod) } : {}),
    };
  }
  return week;
}

/**
 * One day of the `openHours` payload. `lastBooking` is only sent when set: the server reads a
 * missing one as "up to close", which is also what null means, so the two never disagree.
 */
function dayEntry(day: number, hours: DayHoursState): DayHoursDto {
  // A split day is sent as periods only: the server refuses mixing periods with the legacy
  // open/close pair, while single-period days keep the legacy shape.
  if (hours.periods && hours.periods.length > 0) {
    return { day, periods: hours.periods.map(clonePeriod) };
  }
  return hours.lastBooking
    ? { day, open: hours.open, close: hours.close, lastBooking: hours.lastBooking }
    : { day, open: hours.open, close: hours.close };
}

export function buildOpenHoursPayload(
  customHours: boolean,
  weekHours: WeekHours,
  uniform: DayHoursState,
  forceUniformPeriods = false
): DayHoursDto[] {
  const payload: DayHoursDto[] = [];
  for (let day = 1; day <= 7; day++) {
    if (!customHours && forceUniformPeriods) {
      payload.push({
        day,
        periods: [
          {
            open: uniform.open,
            close: uniform.close,
            lastBooking: uniform.lastBooking,
          },
        ],
      });
      continue;
    }
    payload.push(dayEntry(day, customHours ? weekHours[day] : uniform));
  }
  return payload;
}

export function weekHoursFromPayload(openHours: DayHoursDto[]): WeekHours {
  const restored: WeekHours = {};
  for (const entry of openHours) {
    const periods =
      entry.periods && entry.periods.length > 0 ? entry.periods.map(clonePeriod) : null;
    const first = periods?.[0];
    restored[entry.day] = {
      open: first ? (first.open ?? "") : (entry.open ?? ""),
      close: first ? (first.close ?? "") : (entry.close ?? ""),
      lastBooking: first ? (first.lastBooking ?? null) : (entry.lastBooking ?? null),
      ...(periods ? { periods } : {}),
    };
  }
  return restored;
}

export interface RestaurantValidationInput {
  name: string;
  menuUrl: string;
  phoneNumber: string;
  emailAddress: string;
  turnTimes: TurnTimeDto[];
  lastBookingWithinHours: boolean;
  /** False when a day has invalid, overlapping, or cross-day-overlapping periods. */
  openingHoursValid?: boolean;
  maxCoversPerSlot: number | null;
  maxBookingDaysAhead: number | null;
  minBookingNoticeMinutes: number | null;
  minOnlinePartySize: number | null;
  maxOnlinePartySize: number | null;
}

/**
 * Why the save is paused, or null when it can go. These mirror the backend's own validators
 * (UrlValidator, ContactFields): with no Save button to disable there is nothing to grey out,
 * so the reason is stated in the footer instead of the write being silently withheld.
 */
export function getRestaurantBlockedReason(
  input: RestaurantValidationInput,
  t: TFunction
): string | null {
  if (!input.name.trim()) return t("admin.settings.restaurantInfo.blockedNoName");
  const trimmedMenuUrl = input.menuUrl.trim();
  if (
    trimmedMenuUrl &&
    !isServedMenuFile(trimmedMenuUrl) &&
    !isValidUrl(trimmedMenuUrl, WEB_SCHEMES)
  ) {
    return t("admin.settings.restaurantInfo.blockedInvalidMenuUrl");
  }
  if (input.phoneNumber.trim().length > MAX_PHONE_LENGTH) {
    return t("admin.settings.restaurantInfo.blockedPhoneTooLong", { max: MAX_PHONE_LENGTH });
  }
  if (input.emailAddress.trim() && !isValidEmail(input.emailAddress.trim())) {
    return t("admin.settings.restaurantInfo.blockedInvalidEmail");
  }
  if (hasDuplicateTurnTimes(input.turnTimes)) {
    return t("admin.settings.restaurantInfo.blockedDuplicateTurnTimes");
  }
  if (!input.lastBookingWithinHours) {
    return t("admin.settings.restaurantInfo.blockedLastBookingOutsideHours");
  }
  if (input.openingHoursValid === false) {
    return t("admin.settings.restaurantInfo.blockedInvalidOpeningPeriods");
  }
  if (
    input.maxCoversPerSlot !== null &&
    !(Number.isInteger(input.maxCoversPerSlot) && input.maxCoversPerSlot >= 1)
  ) {
    return t("admin.settings.restaurantInfo.blockedInvalidMaxCovers");
  }
  if (
    input.maxBookingDaysAhead !== null &&
    !(Number.isInteger(input.maxBookingDaysAhead) && input.maxBookingDaysAhead <= MAX_HORIZON_DAYS)
  ) {
    return t("admin.settings.restaurantInfo.blockedInvalidHorizon");
  }
  if (
    input.minBookingNoticeMinutes !== null &&
    !(
      Number.isInteger(input.minBookingNoticeMinutes) &&
      input.minBookingNoticeMinutes >= 1 &&
      input.minBookingNoticeMinutes <= MAX_NOTICE_MINUTES
    )
  ) {
    return t("admin.settings.restaurantInfo.blockedInvalidNotice");
  }
  const minParty = input.minOnlinePartySize ?? 1;
  const maxParty = input.maxOnlinePartySize ?? MAX_PARTY_SIZE;
  if (
    !Number.isInteger(minParty) ||
    !Number.isInteger(maxParty) ||
    minParty < 1 ||
    maxParty > MAX_PARTY_SIZE ||
    minParty > maxParty
  ) {
    return t("admin.settings.restaurantInfo.blockedInvalidPartyRange");
  }
  return null;
}

export function restaurantResultToPatch(result: RestaurantDto): Partial<RestaurantDto> {
  return {
    name: result.name,
    address: result.address,
    description: result.description,
    menuUrl: result.menuUrl,
    phoneNumber: result.phoneNumber,
    emailAddress: result.emailAddress,
    openTime: result.openTime,
    closeTime: result.closeTime,
    openHours: result.openHours,
    lastBookingTime: result.lastBookingTime,
    openDays: result.openDays,
    walkInOnly: result.walkInOnly,
    walkInDays: result.walkInDays,
    timezone: result.timezone,
    defaultBookingDurationMinutes: result.defaultBookingDurationMinutes,
    turnTimes: result.turnTimes,
    bookingSlotIntervalMinutes: result.bookingSlotIntervalMinutes,
    maxTableOversizeSeats: result.maxTableOversizeSeats,
    maxCoversPerSlot: result.maxCoversPerSlot,
    guestsChooseTable: result.guestsChooseTable,
    bookingRefFormat: result.bookingRefFormat,
    dateExceptions: result.dateExceptions,
    maxBookingDaysAhead: result.maxBookingDaysAhead,
    minBookingNoticeMinutes: result.minBookingNoticeMinutes,
    minOnlinePartySize: result.minOnlinePartySize,
    maxOnlinePartySize: result.maxOnlinePartySize,
    tags: result.tags,
  };
}
