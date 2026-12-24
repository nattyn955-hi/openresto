using System.Text.Json;
using OpenRestoApi.Core.Application.DTOs;
using OpenRestoApi.Core.Application.Exceptions;
using OpenRestoApi.Core.Application.Utilities;
using OpenRestoApi.Core.Domain;

namespace OpenRestoApi.Core.Application.Services;

/// <summary>
/// The API side of <see cref="OpeningHours"/>: the resolved week handed to clients, and the
/// validated write of per-day hours from an update request.
/// </summary>
public static class OpeningHoursHelper
{
    /// <summary>
    /// Full week of resolved hours (always 7 entries, day 1..7) for API responses.
    /// </summary>
    public static List<DayHoursDto> ResolveWeek(Restaurant restaurant)
    {
        var week = new List<DayHoursDto>(7);
        for (int day = 1; day <= 7; day++)
        {
            List<OpeningHours.ServicePeriod> periods = OpeningHours.GetPeriodsForDay(restaurant, day);
            OpeningHours.ServicePeriod first = periods[0];
            week.Add(new DayHoursDto
            {
                Day = day,
                Open = first.Open,
                Close = first.Close,
                LastBooking = ValidLastBooking(first.LastBooking),
                Periods = periods.Count > 1
                    ? periods.Select(ToPeriodDto).ToList()
                    : null,
            });
        }

        return week;
    }

    /// <summary>
    /// Validates and applies per-day hours from an update request. When every day
    /// of the week ends up with the same single-period hours, they collapse back into the uniform
    /// OpenTime/CloseTime pair (and <see cref="Restaurant.LastBookingTime"/>) and the JSON
    /// override column is cleared. Otherwise every day, last booking time included, lives in
    /// the JSON and the restaurant-wide last booking time is cleared, so one of the two
    /// representations holds the whole week rather than each holding part of it. Split days keep
    /// their <c>periods</c> list and each period's own cutoff.
    /// </summary>
    /// <seealso>OpeningHoursHelperTests.ApplyOpenHours_CollapsesLastBookingIntoTheRestaurantWideValue_WhenUniform</seealso>
    /// <seealso>OpeningHoursHelperTests.ApplyOpenHours_KeepsTheWeekCustom_WhenOnlyTheLastBookingDiffers</seealso>
    public static void ApplyOpenHours(Restaurant restaurant, List<DayHoursDto> openHours)
    {
        bool payloadUsesPeriods = openHours.Any(e => e.Periods is not null);
        if (OpeningHours.HasSplitHours(restaurant) && !payloadUsesPeriods)
        {
            throw new ValidationException("This location has split opening hours. Update it with opening periods so the split days are preserved.")
            {
                Code = ErrorCodes.RestaurantSplitHoursRequirePeriods
            };
        }

        if (openHours.Count == 0)
        {
            restaurant.OpenHoursJson = null;
            return;
        }

        var byDay = new Dictionary<int, OpeningHours.DayHours>();
        foreach (DayHoursDto entry in openHours)
        {
            if (entry.Day < 1 || entry.Day > 7)
            {
                throw new ValidationException("OpenHours entries must use ISO day numbers 1 (Monday) through 7 (Sunday).") { Code = ErrorCodes.RestaurantOpenHoursDayInvalid };
            }

            if (byDay.ContainsKey(entry.Day))
            {
                throw new ValidationException($"OpenHours contains more than one entry for day {entry.Day}.") { Code = ErrorCodes.RestaurantOpenHoursDuplicateDay, Args = new Dictionary<string, object> { ["day"] = entry.Day } };
            }

            if (entry.Periods is null
                && OpeningHours.GetPeriodsForDay(restaurant, entry.Day).Count > 1)
            {
                throw new ValidationException("This location has split opening hours. Update it with opening periods so the split days are preserved.")
                {
                    Code = ErrorCodes.RestaurantSplitHoursRequirePeriods
                };
            }

            List<OpeningHours.ServicePeriod> periods = ReadRequestPeriods(entry);
            byDay[entry.Day] = ToStoredDayHours(periods);
        }

        // Fill any missing days with the currently-effective hours so a partial
        // update never silently changes the untouched days.
        for (int day = 1; day <= 7; day++)
        {
            if (!byDay.ContainsKey(day))
            {
                byDay[day] = ToStoredDayHours(OpeningHours.GetPeriodsForDay(restaurant, day));
            }
        }

        ServicePeriodsHelper.ValidateNoCrossDayOverlap(
            byDay.ToDictionary(kv => kv.Key, kv => StoredPeriods(kv.Value)),
            day => ServiceWindowHelper.IsOpenOnWeekday(restaurant, day));

        List<OpeningHours.ServicePeriod> firstPeriods = StoredPeriods(byDay[1]);
        bool uniform = byDay.Values.All(h =>
        {
            List<OpeningHours.ServicePeriod> periods = StoredPeriods(h);
            return periods.Count == 1
                && firstPeriods.Count == 1
                && periods[0].Open == firstPeriods[0].Open
                && periods[0].Close == firstPeriods[0].Close
                && periods[0].LastBooking == firstPeriods[0].LastBooking;
        });
        if (uniform)
        {
            OpeningHours.ServicePeriod first = firstPeriods[0];
            restaurant.OpenTime = first.Open;
            restaurant.CloseTime = first.Close;
            restaurant.LastBookingTime = first.LastBooking;
            restaurant.OpenHoursJson = null;
        }
        else
        {
            restaurant.LastBookingTime = null;
            restaurant.OpenHoursJson = JsonSerializer.Serialize(
                byDay.OrderBy(kv => kv.Key)
                    .ToDictionary(kv => kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), kv => kv.Value));
        }
    }

    private static List<OpeningHours.ServicePeriod> ReadRequestPeriods(DayHoursDto entry)
    {
        if (entry.Periods is not null)
        {
            if (entry.Open is not null || entry.Close is not null || entry.LastBooking is not null)
            {
                throw new ValidationException("A day must use either opening periods or the legacy open/close pair, not both.")
                {
                    Code = ErrorCodes.RestaurantOpenHoursPeriodsRequired
                };
            }

            return ServicePeriodsHelper.Normalize(
                entry.Periods.Select(p => new OpeningHours.ServicePeriod
                {
                    Open = p.Open ?? "",
                    Close = p.Close ?? "",
                    LastBooking = p.LastBooking
                }).ToList());
        }

        return ServicePeriodsHelper.Normalize(
        [
            new OpeningHours.ServicePeriod
            {
                Open = entry.Open ?? OpeningHourDefaults.Open,
                Close = entry.Close ?? OpeningHourDefaults.Close,
                LastBooking = entry.LastBooking
            }
        ]);
    }

    private static OpeningHours.DayHours ToStoredDayHours(List<OpeningHours.ServicePeriod> periods)
    {
        if (periods.Count == 1)
        {
            return new OpeningHours.DayHours
            {
                Open = periods[0].Open,
                Close = periods[0].Close,
                LastBooking = periods[0].LastBooking,
            };
        }

        return new OpeningHours.DayHours
        {
            Periods = periods.Select(ToDomainPeriod).ToList()
        };
    }

    private static List<OpeningHours.ServicePeriod> StoredPeriods(OpeningHours.DayHours hours)
    {
        if (hours.Periods is { Count: > 0 })
        {
            return hours.Periods.Select(p => new OpeningHours.ServicePeriod
            {
                Open = p.Open,
                Close = p.Close,
                LastBooking = p.LastBooking
            }).ToList();
        }

        return
        [
            new OpeningHours.ServicePeriod
            {
                Open = hours.Open ?? OpeningHourDefaults.Open,
                Close = hours.Close ?? OpeningHourDefaults.Close,
                LastBooking = hours.LastBooking
            }
        ];
    }

    internal static ServicePeriodDto ToPeriodDto(OpeningHours.ServicePeriod period) => new()
    {
        Open = period.Open,
        Close = period.Close,
        LastBooking = ValidLastBooking(period.LastBooking),
    };

    internal static OpeningHours.ServicePeriod ToDomainPeriod(OpeningHours.ServicePeriod period) => new()
    {
        Open = period.Open,
        Close = period.Close,
        LastBooking = period.LastBooking,
    };

    internal static string? ValidLastBooking(string? lastBooking)
        => OpeningHours.IsValidTime(lastBooking) ? lastBooking : null;

    /// <summary>
    /// Applies the restaurant-wide last booking time from a PATCH-style request: an empty value
    /// clears it, anything else must be a valid HH:mm inside the uniform OpenTime/CloseTime
    /// window. Days with their own override keep their own value; see
    /// <see cref="OpeningHours.GetLastBookingForDay"/>.
    /// </summary>
    public static void ApplyLastBookingTime(Restaurant restaurant, string lastBookingTime)
        => restaurant.LastBookingTime = NormalizeLastBooking(restaurant.OpenTime, restaurant.CloseTime, lastBookingTime);

    /// <summary>
    /// The stored form of a last booking time, or null for blank. A value outside the window has
    /// no reading that is not a guess, so it is refused rather than clamped; the cutoff itself
    /// may be the opening time but never the closing time, since no sitting starts at close.
    /// </summary>
    /// <seealso>OpeningHoursHelperTests.ApplyOpenHours_AcceptsALastBookingAtTheOpeningTime</seealso>
    /// <seealso>OpeningHoursHelperTests.ApplyOpenHours_RejectsALastBookingAtTheClosingTime</seealso>
    /// <seealso>OpeningHoursHelperTests.ApplyOpenHours_AcceptsAnAfterMidnightLastBooking_InsideAnOvernightWindow</seealso>
    /// <seealso>OpeningHoursHelperTests.ApplyOpenHours_RejectsALastBookingInTheGapOfAnOvernightWindow</seealso>
    public static string? NormalizeLastBooking(string open, string close, string? lastBooking)
    {
        if (string.IsNullOrWhiteSpace(lastBooking))
        {
            return null;
        }

        if (!OpeningHours.TryParseTime(lastBooking, out int hour, out int minute))
        {
            throw new ValidationException("Last booking time must be a valid HH:mm value (00:00–23:59).") { Code = ErrorCodes.RestaurantOpenHoursTimeInvalid };
        }

        OpeningHours.TryParseTime(open, out int openH, out int openM);
        OpeningHours.TryParseTime(close, out int closeH, out int closeM);
        if (!ServiceWindowHelper.CoversTimeOfDay(new TimeSpan(openH, openM, 0), new TimeSpan(closeH, closeM, 0), new TimeSpan(hour, minute, 0)))
        {
            throw new ValidationException($"Last booking time must fall within that day's opening hours ({open}–{close}).")
            {
                Code = ErrorCodes.RestaurantLastBookingOutsideHours,
                Args = new Dictionary<string, object> { ["open"] = open, ["close"] = close }
            };
        }

        return FormatTime(hour, minute);
    }

    public static string FormatTime(int hour, int minute) =>
        $"{hour:D2}:{minute:D2}";
}
