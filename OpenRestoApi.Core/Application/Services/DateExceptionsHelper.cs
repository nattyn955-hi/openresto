using OpenRestoApi.Core.Application.DTOs;
using OpenRestoApi.Core.Application.Exceptions;
using OpenRestoApi.Core.Application.Utilities;
using OpenRestoApi.Core.Domain;

namespace OpenRestoApi.Core.Application.Services;

/// <summary>
/// The API side of <see cref="DateExceptions"/>: the validated write of a location's date
/// exceptions from an update request, and the list handed back to clients.
/// </summary>
public static class DateExceptionsHelper
{
    /// <summary>The stored exceptions as the API returns them, earliest date first.</summary>
    public static List<DateExceptionDto> ToDtos(Restaurant restaurant)
        => DateExceptions.Parse(restaurant.DateExceptionsJson)
            .Select(e =>
            {
                List<OpeningHours.ServicePeriod>? periods = DateExceptions.GetPeriods(e);
                OpeningHours.ServicePeriod? first = periods is { Count: > 0 } ? periods[0] : null;
                bool special = e.Kind == DateExceptionType.SpecialHours;
                return new DateExceptionDto
                {
                    Date = e.Date,
                    Type = e.Type,
                    Open = special ? first?.Open ?? e.Open : null,
                    Close = special ? first?.Close ?? e.Close : null,
                    LastBooking = special
                        ? OpeningHoursHelper.ValidLastBooking(first?.LastBooking ?? e.LastBooking)
                        : null,
                    Periods = periods is { Count: > 1 }
                        ? periods.Select(OpeningHoursHelper.ToPeriodDto).ToList()
                        : null,
                };
            })
            .ToList();

    /// <summary>
    /// Validates and stores the whole list: every entry needs a real date and a known type, a
    /// date appears at most once, and a special-hours date needs valid hours with any last
    /// booking time inside them. Dates before today in the restaurant's own clock are dropped,
    /// so the list prunes itself as the admin keeps editing it. An empty list clears the column.
    /// Split special-hours entries carry a <c>periods</c> list; a legacy pair-only write is refused
    /// while an active split special-hours date is stored so it cannot collapse it.
    /// </summary>
    /// <seealso>DateExceptionsHelperTests.Apply_RejectsADuplicateDate</seealso>
    /// <seealso>DateExceptionsHelperTests.Apply_RejectsSpecialHoursWithoutATimes</seealso>
    /// <seealso>DateExceptionsHelperTests.Apply_RejectsALastBookingOutsideTheSpecialHours</seealso>
    /// <seealso>DateExceptionsHelperTests.Apply_KeepsTodayAndDropsYesterday</seealso>
    public static void Apply(Restaurant restaurant, List<DateExceptionDto> exceptions, DateTime nowUtc)
    {
        DateOnly today = DateOnly.FromDateTime(TimeZoneHelper.ConvertUtcToLocal(nowUtc, restaurant.Timezone));
        bool payloadUsesPeriods = exceptions.Any(e =>
            e.Periods is not null
            && DateExceptions.ParseType(e.Type) == DateExceptionType.SpecialHours);
        if (DateExceptions.HasSplitSpecialHours(restaurant, today) && !payloadUsesPeriods)
        {
            throw new ValidationException("This location has split special hours. Update it with opening periods so the split days are preserved.")
            {
                Code = ErrorCodes.RestaurantSplitHoursRequirePeriods
            };
        }

        HashSet<DateOnly> storedSplitDates = DateExceptions.Parse(restaurant.DateExceptionsJson)
            .Where(e => e.Kind == DateExceptionType.SpecialHours
                && e.LocalDate is DateOnly date
                && date >= today
                && e.Periods is { Count: > 1 })
            .Select(e => e.LocalDate!.Value)
            .ToHashSet();

        var byDate = new SortedDictionary<DateOnly, DateException>();

        foreach (DateExceptionDto entry in exceptions)
        {
            DateOnly date = DateExceptions.ParseDate(entry.Date)
                ?? throw new ValidationException("Date exceptions must name a date as yyyy-MM-dd.") { Code = ErrorCodes.RestaurantDateExceptionDateInvalid };

            if (byDate.ContainsKey(date))
            {
                throw new ValidationException($"Date exceptions list {entry.Date} more than once.")
                {
                    Code = ErrorCodes.RestaurantDateExceptionDuplicateDate,
                    Args = new Dictionary<string, object> { ["date"] = entry.Date }
                };
            }

            DateExceptionType type = DateExceptions.ParseType(entry.Type)
                ?? throw new ValidationException("Date exception type must be closed, specialHours or walkInOnly.") { Code = ErrorCodes.RestaurantDateExceptionTypeInvalid };

            if (date < today)
            {
                continue;
            }

            if (type == DateExceptionType.SpecialHours
                && entry.Periods is null
                && storedSplitDates.Contains(date))
            {
                throw new ValidationException("This location has split special hours. Update it with opening periods so the split days are preserved.")
                {
                    Code = ErrorCodes.RestaurantSplitHoursRequirePeriods
                };
            }

            byDate[date] = type == DateExceptionType.SpecialHours
                ? SpecialHours(date, entry)
                : new DateException { Date = DateExceptions.FormatDate(date), Type = DateExceptions.TypeName(type) };
        }

        restaurant.DateExceptionsJson = DateExceptions.Serialize(byDate.Values.ToList());
    }

    private static DateException SpecialHours(DateOnly date, DateExceptionDto entry)
    {
        if (entry.Periods is not null)
        {
            if (entry.Open is not null || entry.Close is not null || entry.LastBooking is not null)
            {
                throw new ValidationException($"Special hours on {entry.Date} must use either opening periods or an opening and closing time, not both.")
                {
                    Code = ErrorCodes.RestaurantDateExceptionHoursRequired,
                    Args = new Dictionary<string, object> { ["date"] = entry.Date }
                };
            }

            List<OpeningHours.ServicePeriod> splitPeriods = ServicePeriodsHelper.Normalize(
                entry.Periods.Select(p => new OpeningHours.ServicePeriod
                {
                    Open = p.Open ?? "",
                    Close = p.Close ?? "",
                    LastBooking = p.LastBooking
                }).ToList());
            return BuildSpecialHours(date, splitPeriods);
        }

        if (!OpeningHours.TryParseTime(entry.Open, out _, out _)
            || !OpeningHours.TryParseTime(entry.Close, out _, out _))
        {
            throw new ValidationException($"Special hours on {entry.Date} need an opening and a closing time as HH:mm.")
            {
                Code = ErrorCodes.RestaurantDateExceptionHoursRequired,
                Args = new Dictionary<string, object> { ["date"] = entry.Date }
            };
        }

        OpeningHours.ServicePeriod period = ServicePeriodsHelper.Normalize(
        [
            new OpeningHours.ServicePeriod
            {
                Open = entry.Open!,
                Close = entry.Close!,
                LastBooking = entry.LastBooking
            }
        ])[0];
        return BuildSpecialHours(date, [period]);
    }

    private static DateException BuildSpecialHours(DateOnly date, List<OpeningHours.ServicePeriod> periods)
    {
        if (periods.Count == 1)
        {
            OpeningHours.ServicePeriod period = periods[0];
            return new DateException
            {
                Date = DateExceptions.FormatDate(date),
                Type = DateExceptions.SpecialHoursType,
                Open = period.Open,
                Close = period.Close,
                LastBooking = period.LastBooking,
            };
        }

        return new DateException
        {
            Date = DateExceptions.FormatDate(date),
            Type = DateExceptions.SpecialHoursType,
            Periods = periods.Select(OpeningHoursHelper.ToDomainPeriod).ToList(),
        };
    }
}
