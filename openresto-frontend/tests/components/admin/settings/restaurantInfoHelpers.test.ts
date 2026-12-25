import {
  addPeriodToDay,
  areOpeningHoursValid,
  buildOpenHoursPayload,
  dayPeriodsFromState,
  dayHoursWithPeriods,
  initialWeekHours,
  removePeriodFromDay,
  setDayPeriodAt,
  weekHoursFromPayload,
} from "@/components/admin/settings/restaurantInfoHelpers";
import type { RestaurantDto } from "@/api/restaurants";

const baseRestaurant: RestaurantDto = {
  id: 1,
  name: "Test",
  openTime: "09:00",
  closeTime: "22:00",
  openDays: "1,2,3,4,5",
  timezone: "UTC",
  sections: [],
};

describe("restaurant opening-hours period helpers", () => {
  it("addPeriodToDay splits a normal day into two ordered periods", () => {
    const day = { open: "09:00", close: "22:00", lastBooking: null };
    const next = addPeriodToDay(day);
    expect(dayPeriodsFromState(next)).toEqual([
      { open: "09:00", close: "14:30", lastBooking: null },
      { open: "17:30", close: "22:00", lastBooking: null },
    ]);
    expect(
      areOpeningHoursValid(
        true,
        { 1: next, 2: day, 3: day, 4: day, 5: day, 6: day, 7: day },
        [1],
        day
      )
    ).toBe(true);
  });

  it("addPeriodToDay never turns a late opening into an overnight first period", () => {
    const day = { open: "17:30", close: "22:00", lastBooking: null };
    const next = addPeriodToDay(day);
    const periods = dayPeriodsFromState(next);
    expect(periods).toHaveLength(2);
    expect(periods.every((p) => p.close! > p.open!)).toBe(true);
    expect(periods[0].close! <= periods[1].open!).toBe(true);
  });

  it("addPeriodToDay handles an overnight single period without producing an overlap", () => {
    const day = { open: "18:00", close: "02:00", lastBooking: null };
    const next = addPeriodToDay(day);
    const periods = dayPeriodsFromState(next);
    expect(periods).toHaveLength(2);
    expect(periods[periods.length - 1]).toMatchObject({ open: "18:00", close: "02:00" });
    expect(periods[0].close! > periods[0].open!).toBe(true);
    expect(periods[periods.length - 1].open! >= periods[0].close!).toBe(true);
  });

  it("addPeriodToDay splits an all-day period on quarter-hour boundaries", () => {
    const day = { open: "23:45", close: "23:45", lastBooking: null };
    const next = addPeriodToDay(day);
    const periods = dayPeriodsFromState(next);
    expect(periods).toEqual([
      { open: "00:00", close: "23:45", lastBooking: null },
      { open: "23:45", close: "00:00", lastBooking: null },
    ]);
    expect(areOpeningHoursValid(true, { 1: next }, [1], day)).toBe(true);
  });

  it("edits sort periods, mirror the first period, and remove collapses back safely", () => {
    const split = addPeriodToDay({ open: "09:00", close: "22:00", lastBooking: null });
    const edited = setDayPeriodAt(split, 1, { close: "23:00" });
    expect(edited.open).toBe("09:00");
    expect(edited.periods![1].close).toBe("23:00");
    const removed = removePeriodFromDay(edited, 1);
    expect(removed.periods).toHaveLength(1);
    expect(removed.open).toBe("09:00");
    expect(removed.close).toBe("14:30");
  });

  it("rejects invalid, overlapping, and cross-day-overlapping periods", () => {
    const uniform = { open: "09:00", close: "22:00", lastBooking: null };
    const week = (day: ReturnType<typeof addPeriodToDay>) => ({
      1: day,
      2: uniform,
      3: uniform,
      4: uniform,
      5: uniform,
      6: uniform,
      7: uniform,
    });
    const overnight = { open: "18:00", close: "02:00", lastBooking: null };
    const early = dayHoursWithPeriods(uniform, [{ open: "01:00", close: "05:00" }]);
    const split = dayHoursWithPeriods(uniform, [
      { open: "09:00", close: "14:30" },
      { open: "14:00", close: "22:00" },
    ]);
    expect(areOpeningHoursValid(true, week(split), [1], uniform)).toBe(false);
    expect(
      areOpeningHoursValid(true, { ...week(uniform), 1: overnight, 2: early }, [1, 2], uniform)
    ).toBe(false);
    expect(
      areOpeningHoursValid(true, { ...week(uniform), 7: overnight, 1: early }, [1, 7], uniform)
    ).toBe(false);
    expect(areOpeningHoursValid(true, { ...week(uniform), 7: overnight }, [1, 2], uniform)).toBe(
      true
    );
  });

  it("hydrates split periods as the source of truth for the legacy mirror", () => {
    const hydrated = initialWeekHours({
      ...baseRestaurant,
      openHours: [
        {
          day: 1,
          open: "09:00",
          close: "22:00",
          periods: [
            { open: "11:00", close: "15:00", lastBooking: "14:30" },
            { open: "18:00", close: "23:00", lastBooking: "22:00" },
          ],
        },
      ],
    });
    expect(hydrated[1].open).toBe("11:00");
    expect(hydrated[1].close).toBe("15:00");
    expect(hydrated[1].lastBooking).toBe("14:30");
    expect(hydrated[1].periods).toHaveLength(2);

    const restored = weekHoursFromPayload([
      {
        day: 1,
        periods: [
          { open: "11:00", close: "15:00" },
          { open: "18:00", close: "23:00" },
        ],
      },
    ]);
    expect(restored[1].open).toBe("11:00");
    expect(restored[1].close).toBe("15:00");
    expect(restored[1].periods).toHaveLength(2);
  });

  it("serializes a uniform update as periods when the stored location is split", () => {
    const uniform = { open: "09:00", close: "22:00", lastBooking: null };
    const legacy = buildOpenHoursPayload(false, {}, uniform);
    expect(legacy[0]).toEqual({ day: 1, open: "09:00", close: "22:00" });
    const periods = buildOpenHoursPayload(false, {}, uniform, true);
    expect(periods[0]).toEqual({
      day: 1,
      periods: [{ open: "09:00", close: "22:00", lastBooking: null }],
    });
  });
});
