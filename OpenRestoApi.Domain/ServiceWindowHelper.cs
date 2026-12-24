namespace OpenRestoApi.Core.Domain;

/// <summary>
/// One concrete service period on a local calendar date, with its start and end as local
/// instants (an overnight period ends on the following local date) and its own online
/// last-seating cutoff when it has one.
/// </summary>
public readonly record struct ResolvedServicePeriod(
    DateTime Start,
    DateTime End,
    string? LastBooking,
    DateTime? LastBookingCutoff)
{
    /// <summary>Opening inclusive, closing exclusive.</summary>
    public bool Covers(DateTime local) => local >= Start && local < End;

    /// <summary>
    /// Whether a sitting at <paramref name="local"/> may start in this period: it has to be
    /// inside the period and at or before its cutoff when it has one.
    /// </summary>
    public bool AcceptsBookingAt(DateTime local)
        => Covers(local) && (LastBookingCutoff is not DateTime cutoff || local <= cutoff);
}

/// <summary>
/// The hours a location runs on one calendar date, once the weekly schedule and any
/// <see cref="DateException"/> on that date have been reconciled. <see cref="Periods"/> holds
/// the concrete open periods in chronological order; <see cref="Open"/>/<see cref="Close"/> and
/// <see cref="LastBooking"/> retain the legacy outer-window view for single-period schedules.
/// </summary>
public readonly record struct DaySchedule
{
    public DaySchedule()
    {
        Periods = [];
    }

    public bool IsOpen { get; init; }
    public TimeSpan Open { get; init; }
    public TimeSpan Close { get; init; }
    public string? LastBooking { get; init; }
    public DateExceptionType? Exception { get; init; }
    public IReadOnlyList<ResolvedServicePeriod> Periods { get; init; } = [];
}

/// <summary>
/// The service a location runs on a given date, and whether an instant falls inside one.
/// <para>
/// A period whose close is earlier than its open runs past midnight, and all of it belongs to
/// the day it <em>opened</em>: a 00:30 sitting sold as part of Saturday's 18:00–02:00 service
/// is Saturday's, not Sunday's. Judging that instant against Sunday instead is what let
/// <c>AvailabilityService</c> offer a slot <c>HoldPolicyService</c> then refused, so every
/// caller answers the question here rather than re-deriving it.
/// </para>
/// <para>
/// Every question is asked of a <em>date</em>, never of a weekday: a date exception can close
/// a Monday the week is open on, or open a Sunday with hours of its own, and the weekday alone
/// cannot tell. A date may also run several non-overlapping periods with their own cutoffs.
/// </para>
/// </summary>
/// <seealso>ServiceWindowHelperTests.IsServingAt_AllowsAfterMidnightTailOfThePreviousDaysService</seealso>
/// <seealso>ServiceWindowHelperTests.IsServingAt_RejectsAfterMidnightTailWhenTheOpeningDayIsClosed</seealso>
/// <seealso>ServiceWindowHelperTests.IsServingAt_RejectsAfterMidnightTailAttributedToItsOwnDay</seealso>
public static class ServiceWindowHelper
{
    /// <summary>
    /// Whether the weekday <paramref name="isoDay"/> is one the weekly schedule opens on. An
    /// empty <see cref="Restaurant.OpenDays"/> means every day. Date exceptions are not
    /// consulted: ask <see cref="IsOpenOn(Restaurant, DateTime)"/> about a date.
    /// </summary>
    public static bool IsOpenOnWeekday(Restaurant restaurant, int isoDay)
    {
        HashSet<int> openDays = IsoDay.ParseList(restaurant.OpenDays);
        return openDays.Count == 0 || openDays.Contains(isoDay);
    }

    /// <summary>Whether the location runs a service opening on <paramref name="localDate"/>.</summary>
    public static bool IsOpenOn(Restaurant restaurant, DateTime localDate)
        => ScheduleFor(restaurant, localDate).IsOpen;

    /// <summary>
    /// The schedule for <paramref name="localDate"/>: the weekly hours for its weekday, unless a
    /// date exception closes the date, replaces the hours or keeps the date for walk-ins. A
    /// special-hours date is open whatever the weekly open days say, and carries only the
    /// exception's own last booking times, since the weekly ones were set for different hours.
    /// </summary>
    /// <seealso>ServiceWindowHelperTests.ScheduleFor_ClosesAnOpenWeekdayOnAClosedDate</seealso>
    /// <seealso>ServiceWindowHelperTests.ScheduleFor_OpensAClosedWeekdayWithSpecialHours</seealso>
    /// <seealso>ServiceWindowHelperTests.ScheduleFor_KeepsTheWeeklyHoursOnAWalkInOnlyDate</seealso>
    /// <seealso>ServiceWindowHelperTests.ScheduleFor_DropsTheWeeklyLastBookingOnASpecialHoursDate</seealso>
    public static DaySchedule ScheduleFor(Restaurant restaurant, DateTime localDate)
    {
        int isoDay = IsoDay.Of(localDate);
        List<OpeningHours.ServicePeriod> weeklyPeriods = OpeningHours.GetPeriodsForDay(restaurant, isoDay);
        bool weeklyOpen = IsOpenOnWeekday(restaurant, isoDay);
        DateException? exception = DateExceptions.For(restaurant, localDate);
        DateExceptionType? exceptionKind = exception?.Kind;

        List<OpeningHours.ServicePeriod> rawPeriods;
        bool isOpen;

        switch (exceptionKind)
        {
            case DateExceptionType.Closed:
                rawPeriods = weeklyPeriods;
                isOpen = false;
                break;

            case DateExceptionType.SpecialHours:
                List<OpeningHours.ServicePeriod>? specialPeriods = DateExceptions.GetPeriods(exception!);
                rawPeriods = specialPeriods is { Count: > 0 }
                    ? specialPeriods
                    : [new OpeningHours.ServicePeriod
                    {
                        Open = weeklyPeriods[0].Open,
                        Close = weeklyPeriods[0].Close,
                        LastBooking = exception!.LastBooking
                    }];
                isOpen = true;
                break;

            case DateExceptionType.WalkInOnly:
                rawPeriods = weeklyPeriods;
                isOpen = weeklyOpen;
                break;

            default:
                rawPeriods = weeklyPeriods;
                isOpen = weeklyOpen;
                break;
        }

        DateTime date = localDate.Date;
        if (!isOpen)
        {
            (TimeSpan closedOpen, TimeSpan closedClose) = ParseTimes(rawPeriods[0].Open, rawPeriods[0].Close);
            return new DaySchedule
            {
                IsOpen = false,
                Open = closedOpen,
                Close = closedClose,
                LastBooking = null,
                Exception = exceptionKind,
                Periods = []
            };
        }

        List<ResolvedServicePeriod> periods = rawPeriods
            .Select(p => ResolvePeriod(date, p.Open, p.Close, p.LastBooking))
            .OrderBy(p => p.Start)
            .ToList();

        return new DaySchedule
        {
            IsOpen = true,
            Open = periods[0].Start.TimeOfDay,
            Close = periods[^1].End.TimeOfDay,
            LastBooking = periods[0].LastBooking,
            Exception = exceptionKind,
            Periods = periods
        };
    }

    private static ResolvedServicePeriod ResolvePeriod(
        DateTime localDate,
        string? openTime,
        string? closeTime,
        string? lastBooking)
    {
        (TimeSpan open, TimeSpan close) = ParseTimes(openTime, closeTime);
        DateTime start = localDate.Date + open;
        DateTime end = localDate.Date + close;
        if (end <= start)
        {
            end = end.AddDays(1);
        }

        DateTime? cutoff = null;
        if (OpeningHours.TryParseTime(lastBooking, out int hour, out int minute))
        {
            DateTime candidate = localDate.Date + new TimeSpan(hour, minute, 0);
            if (candidate < start)
            {
                candidate = candidate.AddDays(1);
            }

            if (candidate < end)
            {
                cutoff = candidate;
            }
        }

        string? storedCutoff = OpeningHours.IsValidTime(lastBooking) ? lastBooking : null;
        return new ResolvedServicePeriod(start, end, storedCutoff, cutoff);
    }

    /// <summary>
    /// The concrete period covering the UTC instant <paramref name="utc"/>, if any. A sitting
    /// after midnight resolves to the previous date's overnight period, never the landing date's
    /// daytime hours.
    /// </summary>
    public static ResolvedServicePeriod? ServicePeriodAt(Restaurant restaurant, DateTime utc)
    {
        DateTime local = TimeZoneHelper.ConvertUtcToLocal(utc, restaurant.Timezone);
        return ServicePeriodAtLocal(restaurant, local);
    }

    private static ResolvedServicePeriod? ServicePeriodAtLocal(Restaurant restaurant, DateTime local)
        => FindCoveringPeriod(restaurant, local.Date, local)
            ?? FindCoveringPeriod(restaurant, local.Date.AddDays(-1), local);

    private static ResolvedServicePeriod? FindCoveringPeriod(Restaurant restaurant, DateTime localDate, DateTime local)
    {
        DaySchedule schedule = ScheduleFor(restaurant, localDate);
        if (!schedule.IsOpen)
        {
            return null;
        }

        foreach (ResolvedServicePeriod period in schedule.Periods)
        {
            if (period.Covers(local))
            {
                return period;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether any service the location currently runs covers <paramref name="utc"/>. Two
    /// services can reach it: the one opening on its own local date, and the previous date's,
    /// if that one runs past midnight.
    /// </summary>
    public static bool IsServingAt(Restaurant restaurant, DateTime utc)
        => ServicePeriodAt(restaurant, utc) is not null;

    /// <summary>
    /// Local start and end of the legacy outer window for <paramref name="localDate"/>. An end at
    /// or before the start runs into the next day and is rolled forward, so the pair is always
    /// ordered. Asked of a closed date it still answers with the hours the date would run. For a
    /// split day this is the envelope from the first opening to the last closing; use
    /// <see cref="ScheduleFor"/>.<see cref="DaySchedule.Periods"/> for the concrete periods.
    /// </summary>
    public static (DateTime Start, DateTime End) LocalWindowFor(Restaurant restaurant, DateTime localDate)
    {
        DaySchedule schedule = ScheduleFor(restaurant, localDate);

        DateTime start = localDate.Date + schedule.Open;
        DateTime end = localDate.Date + schedule.Close;
        return (start, end <= start ? end.AddDays(1) : end);
    }

    /// <summary>
    /// UTC range <c>[Start, End)</c> belonging to the service day <paramref name="referenceDate"/>.
    /// When the previous day ran an overnight service, this day starts where that overnight tail
    /// closed (instead of midnight) so yesterday's after-midnight sittings stay on yesterday's
    /// timetable; when this day itself runs past midnight, the range extends to its closing time
    /// on the following morning. Daytime, 24-hour, and closed days fall back to midnight
    /// boundaries, matching <see cref="TimeZoneHelper.GetUtcRangeForLocalDay"/>.
    /// </summary>
    /// <seealso>ServiceWindowHelperTests.UtcRangeForServiceDay_IncludesAfterMidnightTailAndExcludesPreviousDaysTail</seealso>
    /// <seealso>ServiceWindowHelperTests.UtcRangeForServiceDay_MatchesCalendarDayForDaytimeSchedule</seealso>
    public static (DateTime Start, DateTime End) UtcRangeForServiceDay(Restaurant restaurant, DateTime referenceDate)
    {
        TimeZoneInfo tz = TimeZoneHelper.Resolve(restaurant.Timezone);
        DateTime localDay = referenceDate.Kind == DateTimeKind.Utc
            ? TimeZoneInfo.ConvertTimeFromUtc(referenceDate, tz).Date
            : referenceDate.Date;

        DateTime localStart = DateTime.SpecifyKind(ServiceDayBoundaryLocal(restaurant, localDay), DateTimeKind.Unspecified);
        DateTime localEnd = DateTime.SpecifyKind(ServiceDayBoundaryLocal(restaurant, localDay.AddDays(1)), DateTimeKind.Unspecified);

        return (ToValidUtc(localStart, tz), ToValidUtc(localEnd, tz));
    }

    private static DateTime ServiceDayBoundaryLocal(Restaurant restaurant, DateTime localDate)
    {
        DateTime localMidnight = localDate.Date;
        DaySchedule prev = ScheduleFor(restaurant, localMidnight.AddDays(-1));

        DateTime? previousTailEnd = null;
        if (prev.IsOpen)
        {
            foreach (ResolvedServicePeriod period in prev.Periods)
            {
                if (period.End > localMidnight && (previousTailEnd is null || period.End > previousTailEnd))
                {
                    previousTailEnd = period.End;
                }
            }
        }

        if (previousTailEnd is not DateTime tailEnd)
        {
            return localMidnight;
        }

        DaySchedule curr = ScheduleFor(restaurant, localMidnight);
        if (curr.IsOpen && curr.Periods.Count > 0 && curr.Periods[0].Start < tailEnd)
        {
            return curr.Periods[0].Start;
        }

        return tailEnd;
    }

    private static DateTime ToValidUtc(DateTime local, TimeZoneInfo tz)
    {
        while (tz.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, tz);
    }

    /// <summary>
    /// Whether a new online booking may start at <paramref name="utc"/>: the instant has to be
    /// inside a service period, as <see cref="IsServingAt"/> judges it, and at or before that
    /// period's last booking time when it has one. A period's cutoff belongs to the day the
    /// period opened, so an after-midnight cutoff is measured against the previous day's service
    /// and a sitting in the tail is judged against the tail's own cutoff, never the landing day's.
    /// </summary>
    /// <seealso>ServiceWindowHelperTests.IsAcceptingBookingsAt_AllowsTheLastBookingTimeItself</seealso>
    /// <seealso>ServiceWindowHelperTests.IsAcceptingBookingsAt_RefusesOneSlotAfterTheLastBookingTime</seealso>
    /// <seealso>ServiceWindowHelperTests.IsAcceptingBookingsAt_MeasuresAnAfterMidnightCutoffFromTheOpeningDay</seealso>
    public static bool IsAcceptingBookingsAt(Restaurant restaurant, DateTime utc)
    {
        DateTime local = TimeZoneHelper.ConvertUtcToLocal(utc, restaurant.Timezone);
        return ServicePeriodAtLocal(restaurant, local) is ResolvedServicePeriod period
            && period.AcceptsBookingAt(local);
    }

    /// <summary>
    /// Whether <paramref name="utc"/> lands on a start time the availability grid offers — an
    /// exact multiple of <see cref="Restaurant.EffectiveSlotIntervalMinutes"/> from the opening
    /// of the service period covering it, with no sub-minute remainder.
    /// </summary>
    /// <seealso>ServiceWindowHelperTests.IsOnBookingSlotInterval_AcceptsSlotsOnTheConfiguredInterval</seealso>
    /// <seealso>ServiceWindowHelperTests.IsOnBookingSlotInterval_RejectsOffIntervalAndSubMinuteTimes</seealso>
    /// <seealso>ServiceWindowHelperTests.IsOnBookingSlotInterval_MeasuresAnAfterMidnightSittingFromTheOpeningDay</seealso>
    public static bool IsOnBookingSlotInterval(Restaurant restaurant, DateTime utc)
    {
        DateTime local = TimeZoneHelper.ConvertUtcToLocal(utc, restaurant.Timezone);
        if (ServicePeriodAtLocal(restaurant, local) is not ResolvedServicePeriod period)
        {
            return false;
        }

        long intervalTicks = TimeSpan.FromMinutes(restaurant.EffectiveSlotIntervalMinutes()).Ticks;
        long elapsedTicks = (local - period.Start).Ticks;
        return elapsedTicks >= 0 && elapsedTicks % intervalTicks == 0;
    }

    /// <summary>
    /// Local instant after which the legacy single period opening on <paramref name="localDate"/>
    /// takes no new booking, anchored the way <see cref="LocalWindowFor"/> anchors the window: a
    /// cutoff that reads earlier than the opening belongs to the next morning. Null when the date
    /// has no last booking time, and also when the stored value falls outside the window, since
    /// validation keeps it inside and a value outside has no reading that is not a guess. For a
    /// split day use the per-period <see cref="ResolvedServicePeriod.LastBookingCutoff"/> values.
    /// </summary>
    /// <seealso>ServiceWindowHelperTests.LastBookingCutoffFor_RollsACutoffBeforeOpeningIntoTheNextMorning</seealso>
    /// <seealso>ServiceWindowHelperTests.LastBookingCutoffFor_IgnoresACutoffOutsideTheWindow</seealso>
    public static DateTime? LastBookingCutoffFor(Restaurant restaurant, DateTime localDate)
    {
        DaySchedule schedule = ScheduleFor(restaurant, localDate);
        return schedule.Periods.Count > 0 ? schedule.Periods[0].LastBookingCutoff : null;
    }

    /// <summary>
    /// When the service running or still to come today ends, as a UTC instant, or null when
    /// nothing is left of today: the date is closed, or all its periods have already ended. The
    /// tail of yesterday's overnight service counts as today's current service while it runs, and
    /// the end is the closing time rather than the last booking time, because the pause gate
    /// (<see cref="Restaurant.IsPausedFor"/>) leaves its end instant bookable, which would leave
    /// the cutoff slot itself open. On a split day between lunch and dinner this is dinner's close.
    /// </summary>
    /// <seealso>ServiceWindowHelperTests.EndOfServiceToday_IsTodaysClose_BetweenOpeningAndClose</seealso>
    /// <seealso>ServiceWindowHelperTests.EndOfServiceToday_IsTodaysClose_BeforeTodaysService</seealso>
    /// <seealso>ServiceWindowHelperTests.EndOfServiceToday_IsNull_AfterTodaysService</seealso>
    /// <seealso>ServiceWindowHelperTests.EndOfServiceToday_IsNull_OnAClosedDate</seealso>
    /// <seealso>ServiceWindowHelperTests.EndOfServiceToday_FollowsYesterdaysServicePastMidnight</seealso>
    public static DateTime? EndOfServiceToday(Restaurant restaurant, DateTime nowUtc)
    {
        DateTime local = TimeZoneHelper.ConvertUtcToLocal(nowUtc, restaurant.Timezone);
        DateTime today = local.Date;
        DateTime yesterday = today.AddDays(-1);

        DaySchedule yesterdaySchedule = ScheduleFor(restaurant, yesterday);
        if (yesterdaySchedule.IsOpen)
        {
            DateTime? runningTailEnd = LatestPeriodEndAfter(yesterdaySchedule, end => end > today && local < end);
            if (runningTailEnd is DateTime tailEnd)
            {
                return TimeZoneHelper.ConvertLocalToUtc(tailEnd, restaurant.Timezone);
            }
        }

        DaySchedule todaySchedule = ScheduleFor(restaurant, today);
        if (todaySchedule.IsOpen)
        {
            DateTime? close = LatestPeriodEndAfter(todaySchedule, end => local < end);
            if (close is DateTime todayClose)
            {
                return TimeZoneHelper.ConvertLocalToUtc(todayClose, restaurant.Timezone);
            }
        }

        return null;
    }

    private static DateTime? LatestPeriodEndAfter(DaySchedule schedule, Func<DateTime, bool> acceptsEnd)
    {
        DateTime? latest = null;
        foreach (ResolvedServicePeriod period in schedule.Periods)
        {
            if (acceptsEnd(period.End) && (latest is null || period.End > latest))
            {
                latest = period.End;
            }
        }

        return latest;
    }

    /// <summary>
    /// Whether <paramref name="time"/> is a moment a service running <paramref name="open"/> to
    /// <paramref name="close"/> is serving: opening inclusive, closing exclusive, the two equal
    /// meaning all day, and a close before the open wrapping past midnight.
    /// </summary>
    /// <seealso>ServiceWindowHelperTests.CoversTimeOfDay_WrapsPastMidnight</seealso>
    public static bool CoversTimeOfDay(TimeSpan open, TimeSpan close, TimeSpan time)
    {
        if (open == close)
        {
            return true;
        }

        return close < open ? time >= open || time < close : time >= open && time < close;
    }

    private static (TimeSpan Open, TimeSpan Close) ParseTimes(string? openTime, string? closeTime)
    {
        TryParseTimes(openTime, closeTime, out TimeSpan open, out TimeSpan close);
        return (open, close);
    }

    /// <summary>
    /// Both times as spans, falling back to the defaults for a value that does not parse so a
    /// stale row still yields a window. False when either fell back.
    /// </summary>
    private static bool TryParseTimes(string? openTime, string? closeTime, out TimeSpan open, out TimeSpan close)
    {
        bool openValid = OpeningHours.TryParseTime(openTime, out int openHour, out int openMin);
        if (!openValid)
        {
            (openHour, openMin) = OpeningHourDefaults.OpenAt;
        }

        bool closeValid = OpeningHours.TryParseTime(closeTime, out int closeHour, out int closeMin);
        if (!closeValid)
        {
            (closeHour, closeMin) = OpeningHourDefaults.CloseAt;
        }

        open = new TimeSpan(openHour, openMin, 0);
        close = new TimeSpan(closeHour, closeMin, 0);
        return openValid && closeValid;
    }
}
