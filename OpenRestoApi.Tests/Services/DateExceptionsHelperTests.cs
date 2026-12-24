using OpenRestoApi.Core.Application.DTOs;
using OpenRestoApi.Core.Application.Exceptions;
using OpenRestoApi.Core.Application.Services;
using OpenRestoApi.Core.Application.Utilities;
using OpenRestoApi.Core.Domain;

namespace OpenRestoApi.Tests.Services;

public class DateExceptionsHelperTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private static Restaurant NewRestaurant(string timezone = "UTC") => new()
    {
        Id = 1,
        Name = "T",
        OpenTime = "09:00",
        CloseTime = "22:00",
        Timezone = timezone,
    };

    private static DateExceptionDto Closed(string date) => new() { Date = date, Type = "closed" };

    private static DateExceptionDto Special(string date, string open, string close, string? lastBooking = null)
        => new() { Date = date, Type = "specialHours", Open = open, Close = close, LastBooking = lastBooking };

    [Fact]
    public void Apply_StoresTheListInDateOrder_AndReadsItBack()
    {
        Restaurant r = NewRestaurant();

        DateExceptionsHelper.Apply(r, [Special("2026-12-31", "18:00", "1:00", "23:00"), Closed("2026-12-25"),
            new DateExceptionDto { Date = "2026-12-24", Type = "walkInOnly", Open = "ignored" }], Now);
        List<DateExceptionDto> dtos = DateExceptionsHelper.ToDtos(r);

        Assert.Equal(["2026-12-24", "2026-12-25", "2026-12-31"], dtos.Select(d => d.Date));
        Assert.Equal(["walkInOnly", "closed", "specialHours"], dtos.Select(d => d.Type));
        Assert.Null(dtos[0].Open);
        Assert.Equal("18:00", dtos[2].Open);
        Assert.Equal("01:00", dtos[2].Close);
        Assert.Equal("23:00", dtos[2].LastBooking);
    }

    [Fact]
    public void Apply_ClearsTheColumnForAnEmptyList()
    {
        Restaurant r = NewRestaurant();
        r.DateExceptionsJson = """[{"date":"2026-12-25","type":"closed"}]""";

        DateExceptionsHelper.Apply(r, [], Now);

        Assert.Null(r.DateExceptionsJson);
    }

    [Fact]
    public void Apply_KeepsTodayAndDropsYesterday()
    {
        Restaurant r = NewRestaurant();

        DateExceptionsHelper.Apply(r, [Closed("2026-06-14"), Closed("2026-06-15")], Now);

        Assert.Equal(["2026-06-15"], DateExceptionsHelper.ToDtos(r).Select(d => d.Date));
    }

    [Fact]
    public void Apply_JudgesTodayInTheRestaurantsOwnClock()
    {
        // 23:30 UTC on the 14th is already the 15th in Tokyo, so the 14th is gone there.
        Restaurant r = NewRestaurant(timezone: "Asia/Tokyo");

        DateExceptionsHelper.Apply(r, [Closed("2026-06-14")], new DateTime(2026, 6, 14, 23, 30, 0, DateTimeKind.Utc));

        Assert.Null(r.DateExceptionsJson);
    }

    [Fact]
    public void Apply_RejectsADuplicateDate()
    {
        ValidationException ex = Assert.Throws<ValidationException>(
            () => DateExceptionsHelper.Apply(NewRestaurant(), [Closed("2026-12-25"), Special("2026-12-25", "12:00", "16:00")], Now));

        Assert.Equal(ErrorCodes.RestaurantDateExceptionDuplicateDate, ex.Code);
    }

    [Fact]
    public void Apply_RejectsAnUnparseableDate()
    {
        ValidationException ex = Assert.Throws<ValidationException>(
            () => DateExceptionsHelper.Apply(NewRestaurant(), [Closed("25/12/2026")], Now));

        Assert.Equal(ErrorCodes.RestaurantDateExceptionDateInvalid, ex.Code);
    }

    [Fact]
    public void Apply_RejectsAnUnknownType()
    {
        ValidationException ex = Assert.Throws<ValidationException>(
            () => DateExceptionsHelper.Apply(NewRestaurant(), [new DateExceptionDto { Date = "2026-12-25", Type = "holiday" }], Now));

        Assert.Equal(ErrorCodes.RestaurantDateExceptionTypeInvalid, ex.Code);
    }

    [Fact]
    public void Apply_RejectsSpecialHoursWithoutATimes()
    {
        ValidationException ex = Assert.Throws<ValidationException>(
            () => DateExceptionsHelper.Apply(NewRestaurant(), [Special("2026-12-31", "18:00", "")], Now));

        Assert.Equal(ErrorCodes.RestaurantDateExceptionHoursRequired, ex.Code);
    }

    [Fact]
    public void Apply_RejectsALastBookingOutsideTheSpecialHours()
    {
        ValidationException ex = Assert.Throws<ValidationException>(
            () => DateExceptionsHelper.Apply(NewRestaurant(), [Special("2026-12-31", "12:00", "16:00", "17:00")], Now));

        Assert.Equal(ErrorCodes.RestaurantLastBookingOutsideHours, ex.Code);
    }

    [Fact]
    public void LegacySave_RejectsReplacingASplitSpecialHoursDate()
    {
        const string stored = """[{"date":"2026-12-31","type":"specialHours","periods":[{"open":"11:00","close":"15:00"},{"open":"18:00","close":"01:00"}]}]""";
        Restaurant r = NewRestaurant();
        r.DateExceptionsJson = stored;

        ValidationException ex = Assert.Throws<ValidationException>(
            () => DateExceptionsHelper.Apply(r, [Closed("2026-12-31")], Now));

        Assert.Equal(ErrorCodes.RestaurantSplitHoursRequirePeriods, ex.Code);
        Assert.Equal(stored, r.DateExceptionsJson);
    }

    [Fact]
    public void LegacySave_AllowsPruningAPastSplitSpecialHoursDate()
    {
        Restaurant r = NewRestaurant();
        r.DateExceptionsJson = """[{"date":"2026-01-01","type":"specialHours","periods":[{"open":"11:00","close":"15:00"},{"open":"18:00","close":"01:00"}]}]""";

        DateExceptionsHelper.Apply(r, [], Now);

        Assert.Null(r.DateExceptionsJson);
    }

    [Fact]
    public void GetPeriods_ReadsSplitSpecialHours()
    {
        var exception = new DateException
        {
            Date = "2026-12-31",
            Type = "specialHours",
            Periods =
            [
                new() { Open = "11:00", Close = "15:00", LastBooking = "14:30" },
                new() { Open = "18:00", Close = "01:00", LastBooking = "23:00" }
            ]
        };

        List<OpeningHours.ServicePeriod>? periods = DateExceptions.GetPeriods(exception);

        Assert.NotNull(periods);
        Assert.Equal(2, periods.Count);
        Assert.Equal("23:00", periods[1].LastBooking);
    }

    [Fact]
    public void Apply_AcceptsALastBookingInsideAnOvernightSpecialWindow()
    {
        Restaurant r = NewRestaurant();

        DateExceptionsHelper.Apply(r, [Special("2026-12-31", "18:00", "02:00", "00:30")], Now);

        Assert.Equal("00:30", DateExceptionsHelper.ToDtos(r).Single().LastBooking);
    }

    // ── Split special-hours DTOs ──────────────────────────────────────────────

    [Fact]
    public void ToDtos_ExposesSplitSpecialHoursAndLegacyFieldsAsTheFirstPeriod()
    {
        Restaurant r = NewRestaurant();
        r.DateExceptionsJson = """[{"date":"2026-12-31","type":"specialHours","periods":[{"open":"11:00","close":"15:00","lastBooking":"14:30"},{"open":"18:00","close":"01:00","lastBooking":"23:30"}]}]""";

        DateExceptionDto dto = DateExceptionsHelper.ToDtos(r).Single();

        Assert.Equal("11:00", dto.Open);
        Assert.Equal("15:00", dto.Close);
        Assert.Equal("14:30", dto.LastBooking);
        Assert.Equal(2, dto.Periods!.Count);
        Assert.Equal(["11:00", "18:00"], dto.Periods.Select(p => p.Open));
        Assert.Equal(["14:30", "23:30"], dto.Periods.Select(p => p.LastBooking));
    }

    [Fact]
    public void Apply_RoundTripsSplitSpecialHoursWithPerPeriodCutoffs()
    {
        Restaurant r = NewRestaurant();
        DateExceptionDto split = new()
        {
            Date = "2026-12-31",
            Type = "specialHours",
            Periods =
            [
                new ServicePeriodDto { Open = "11:00", Close = "15:00", LastBooking = "14:30" },
                new ServicePeriodDto { Open = "18:00", Close = "01:00", LastBooking = "23:30" }
            ]
        };

        DateExceptionsHelper.Apply(r, [split], Now);

        DateExceptionDto dto = DateExceptionsHelper.ToDtos(r).Single();
        Assert.Equal(2, dto.Periods!.Count);
        Assert.Equal("23:30", dto.Periods[1].LastBooking);
        Assert.Contains("\"periods\"", r.DateExceptionsJson);
    }

    [Fact]
    public void Apply_RejectsMixingPeriodsWithLegacyFieldsOnSpecialHours()
    {
        Restaurant r = NewRestaurant();
        DateExceptionDto mixed = new()
        {
            Date = "2026-12-31",
            Type = "specialHours",
            Open = "11:00",
            Close = "23:00",
            Periods = [new ServicePeriodDto { Open = "11:00", Close = "15:00" }, new ServicePeriodDto { Open = "18:00", Close = "23:00" }]
        };

        ValidationException ex = Assert.Throws<ValidationException>(() => DateExceptionsHelper.Apply(r, [mixed], Now));
        Assert.Equal(ErrorCodes.RestaurantDateExceptionHoursRequired, ex.Code);
    }

    [Fact]
    public void Apply_RejectsEmptyPeriodsOnSpecialHours()
    {
        Restaurant r = NewRestaurant();
        DateExceptionDto empty = new() { Date = "2026-12-31", Type = "specialHours", Periods = [] };

        ValidationException ex = Assert.Throws<ValidationException>(() => DateExceptionsHelper.Apply(r, [empty], Now));
        Assert.Equal(ErrorCodes.RestaurantOpenHoursPeriodsRequired, ex.Code);
    }

    [Fact]
    public void Apply_AllowsReplacingSplitSpecialHoursWithPeriods()
    {
        Restaurant r = NewRestaurant();
        r.DateExceptionsJson = """[{"date":"2026-12-31","type":"specialHours","periods":[{"open":"11:00","close":"15:00"},{"open":"18:00","close":"01:00"}]}]""";
        DateExceptionDto replacement = new()
        {
            Date = "2026-12-31",
            Type = "specialHours",
            Periods = [new ServicePeriodDto { Open = "10:00", Close = "16:00", LastBooking = "15:00" }]
        };

        DateExceptionsHelper.Apply(r, [replacement], Now);

        DateExceptionDto dto = DateExceptionsHelper.ToDtos(r).Single();
        Assert.Null(dto.Periods);
        Assert.Equal("10:00", dto.Open);
        Assert.Equal("15:00", dto.LastBooking);
    }
}
