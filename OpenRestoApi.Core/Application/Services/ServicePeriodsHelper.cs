using OpenRestoApi.Core.Application.Exceptions;
using OpenRestoApi.Core.Application.Utilities;
using OpenRestoApi.Core.Domain;

namespace OpenRestoApi.Core.Application.Services;

/// <summary>Validates and normalizes the opening periods of one service day.</summary>
public static class ServicePeriodsHelper
{
    /// <seealso>ServicePeriodsHelperTests.Normalize_RejectsOverlappingPeriods</seealso>
    /// <seealso>ServicePeriodsHelperTests.Normalize_AllowsAdjacentPeriodsWithDifferentCutoffs</seealso>
    /// <seealso>ServicePeriodsHelperTests.Normalize_RejectsAnOvernightPeriodBeforeAnotherPeriod</seealso>
    public static List<OpeningHours.ServicePeriod> Normalize(IReadOnlyList<OpeningHours.ServicePeriod> periods)
    {
        if (periods.Count == 0)
        {
            throw new ValidationException("A service day needs at least one opening period.")
            {
                Code = ErrorCodes.RestaurantOpenHoursPeriodsRequired
            };
        }

        var normalized = new List<OpeningHours.ServicePeriod>(periods.Count);
        foreach (OpeningHours.ServicePeriod period in periods)
        {
            if (!OpeningHours.TryParseTime(period.Open, out int openH, out int openM)
                || !OpeningHours.TryParseTime(period.Close, out int closeH, out int closeM))
            {
                throw new ValidationException("Opening periods need valid HH:mm opening and closing times.")
                {
                    Code = ErrorCodes.RestaurantOpenHoursTimeInvalid
                };
            }

            string open = OpeningHoursHelper.FormatTime(openH, openM);
            string close = OpeningHoursHelper.FormatTime(closeH, closeM);
            normalized.Add(new OpeningHours.ServicePeriod
            {
                Open = open,
                Close = close,
                LastBooking = OpeningHoursHelper.NormalizeLastBooking(open, close, period.LastBooking)
            });
        }

        normalized = normalized.OrderBy(p => Minutes(p.Open)).ToList();
        if (normalized.Count > 1)
        {
            if (normalized.Any(p => p.Open == p.Close))
            {
                throw new ValidationException("An all-day period cannot be combined with another period.")
                {
                    Code = ErrorCodes.RestaurantOpenHoursAllDayWithOthers
                };
            }

            if (normalized.Take(normalized.Count - 1).Any(p => Minutes(p.Close) < Minutes(p.Open)))
            {
                throw new ValidationException("A period that runs past midnight must be the last period of that day.")
                {
                    Code = ErrorCodes.RestaurantOpenHoursOvernightNotLast
                };
            }

            for (int i = 1; i < normalized.Count; i++)
            {
                if (Minutes(normalized[i].Open) < Minutes(normalized[i - 1].Close))
                {
                    throw new ValidationException("Opening periods must not overlap.")
                    {
                        Code = ErrorCodes.RestaurantOpenHoursPeriodsOverlap
                    };
                }
            }
        }

        return normalized;
    }

    /// <summary>
    /// Rejects windows that overlap across adjacent open days, such as Friday's 18:00–02:00
    /// service and Saturday's 01:00–05:00 service. The second week catches Sunday running into Monday.
    /// </summary>
    public static void ValidateNoCrossDayOverlap(
        IReadOnlyDictionary<int, List<OpeningHours.ServicePeriod>> week,
        Func<int, bool> isOpenOnWeekday)
    {
        var intervals = new List<(int Start, int End)>();
        for (int offset = 0; offset < 14; offset++)
        {
            int day = offset % 7 + 1;
            if (!isOpenOnWeekday(day) || !week.TryGetValue(day, out List<OpeningHours.ServicePeriod>? periods))
            {
                continue;
            }

            foreach (OpeningHours.ServicePeriod period in periods)
            {
                int start = Minutes(period.Open);
                int close = Minutes(period.Close);
                int duration = close > start ? close - start : 1440 - start + close;
                intervals.Add((offset * 1440 + start, offset * 1440 + start + duration));
            }
        }

        intervals.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 1; i < intervals.Count; i++)
        {
            if (intervals[i].Start < intervals[i - 1].End)
            {
                throw new ValidationException("Opening periods on adjacent days must not overlap.")
                {
                    Code = ErrorCodes.RestaurantOpenHoursPeriodsOverlap
                };
            }
        }
    }

    private static int Minutes(string time)
    {
        if (!OpeningHours.TryParseTime(time, out int hour, out int minute))
        {
            throw new InvalidOperationException("Period times are validated before sorting.");
        }

        return hour * 60 + minute;
    }
}
