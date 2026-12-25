using OpenRestoApi.Core.Application.Exceptions;
using OpenRestoApi.Core.Application.Services;
using OpenRestoApi.Core.Application.Utilities;
using OpenRestoApi.Core.Domain;

namespace OpenRestoApi.Tests.Services;

public class ServicePeriodsHelperTests
{
    private static OpeningHours.ServicePeriod Period(string open, string close, string? lastBooking = null)
        => new() { Open = open, Close = close, LastBooking = lastBooking };

    [Fact]
    public void Normalize_SortsAndFormatsPeriods()
    {
        List<OpeningHours.ServicePeriod> normalized = ServicePeriodsHelper.Normalize(
            [Period("18:0", "23:00", "21:5"), Period("11:00", "15:00", "14:30")]);

        Assert.Equal(["11:00", "18:00"], normalized.Select(p => p.Open));
        Assert.Equal(["15:00", "23:00"], normalized.Select(p => p.Close));
        Assert.Equal(["14:30", "21:05"], normalized.Select(p => p.LastBooking));
    }

    [Fact]
    public void Normalize_AllowsAdjacentPeriodsWithDifferentCutoffs()
    {
        List<OpeningHours.ServicePeriod> normalized = ServicePeriodsHelper.Normalize(
            [Period("11:00", "17:00", "14:30"), Period("17:00", "23:00", "21:00")]);

        Assert.Equal(2, normalized.Count);
    }

    [Fact]
    public void Normalize_RejectsOverlappingPeriods()
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            ServicePeriodsHelper.Normalize([Period("11:00", "16:00"), Period("15:00", "23:00")]));

        Assert.Equal(ErrorCodes.RestaurantOpenHoursPeriodsOverlap, ex.Code);
    }

    [Fact]
    public void Normalize_RejectsAnOvernightPeriodBeforeAnotherPeriod()
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            ServicePeriodsHelper.Normalize([Period("18:00", "02:00"), Period("22:00", "23:00")]));

        Assert.Equal(ErrorCodes.RestaurantOpenHoursOvernightNotLast, ex.Code);
    }

    [Fact]
    public void Normalize_AcceptsAnOvernightPeriodAsTheLastPeriod()
    {
        List<OpeningHours.ServicePeriod> normalized = ServicePeriodsHelper.Normalize(
            [Period("11:00", "15:00"), Period("18:00", "02:00", "01:00")]);

        Assert.Equal("02:00", normalized[^1].Close);
        Assert.Equal("01:00", normalized[^1].LastBooking);
    }

    [Fact]
    public void Normalize_RejectsAnAllDayPeriodCombinedWithAnother()
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            ServicePeriodsHelper.Normalize([Period("10:00", "10:00"), Period("18:00", "23:00")]));

        Assert.Equal(ErrorCodes.RestaurantOpenHoursAllDayWithOthers, ex.Code);
    }

    [Fact]
    public void Normalize_RejectsLastBookingOutsideItsOwnPeriod()
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            ServicePeriodsHelper.Normalize([Period("11:00", "15:00", "21:00")]));

        Assert.Equal(ErrorCodes.RestaurantLastBookingOutsideHours, ex.Code);
    }

    [Fact]
    public void ValidateNoCrossDayOverlap_RejectsAnOvernightTailCoveredByTheNextDay()
    {
        var week = new Dictionary<int, List<OpeningHours.ServicePeriod>>
        {
            [5] = [Period("18:00", "02:00")],
            [6] = [Period("01:00", "05:00")]
        };

        ValidationException ex = Assert.Throws<ValidationException>(() =>
            ServicePeriodsHelper.ValidateNoCrossDayOverlap(week, _ => true));

        Assert.Equal(ErrorCodes.RestaurantOpenHoursPeriodsOverlap, ex.Code);
    }

    [Fact]
    public void ValidateNoCrossDayOverlap_RejectsASplitDaysOvernightTailCoveredByTheNextDay()
    {
        var week = new Dictionary<int, List<OpeningHours.ServicePeriod>>
        {
            [5] = [Period("11:00", "15:00"), Period("18:00", "02:00")],
            [6] = [Period("01:00", "05:00")]
        };

        ValidationException ex = Assert.Throws<ValidationException>(() =>
            ServicePeriodsHelper.ValidateNoCrossDayOverlap(week, _ => true));

        Assert.Equal(ErrorCodes.RestaurantOpenHoursPeriodsOverlap, ex.Code);
        Assert.Equal("Opening periods on adjacent days must not overlap.", ex.Message);
    }

    [Fact]
    public void ValidateNoCrossDayOverlap_AllowsTheNextDayToOpenWhenTheOvernightServiceCloses()
    {
        var week = new Dictionary<int, List<OpeningHours.ServicePeriod>>
        {
            [5] = [Period("18:00", "02:00")],
            [6] = [Period("02:00", "05:00")]
        };

        ServicePeriodsHelper.ValidateNoCrossDayOverlap(week, _ => true);
    }

    [Fact]
    public void Normalize_RejectsAnEmptyDay()
    {
        ValidationException ex = Assert.Throws<ValidationException>(() =>
            ServicePeriodsHelper.Normalize([]));

        Assert.Equal(ErrorCodes.RestaurantOpenHoursPeriodsRequired, ex.Code);
    }
}
