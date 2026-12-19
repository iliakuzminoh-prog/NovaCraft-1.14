using NovaCraft.Effects;
using Xunit;

namespace NovaCraft.Tests;

public sealed class NewYearScheduleTests
{
    [Theory]
    [InlineData(2026, 12, 19, false)]
    [InlineData(2026, 12, 20, true)]
    [InlineData(2026, 12, 31, true)]
    [InlineData(2027, 1, 10, true)]
    [InlineData(2027, 1, 11, false)]
    public void TreeSeasonCoversHolidays(int y, int m, int d, bool expected)
    {
        Assert.Equal(expected, NewYearSchedule.IsTreeSeason(new DateTime(y, m, d, 12, 0, 0)));
    }

    [Fact]
    public void FireworksRunForSixtySecondsFromMidnight()
    {
        Assert.Equal(60, NewYearSchedule.FireworksSecondsLeft(new DateTime(2027, 1, 1, 0, 0, 0)));
        Assert.Equal(1, NewYearSchedule.FireworksSecondsLeft(new DateTime(2027, 1, 1, 0, 0, 59)));
        Assert.Equal(0, NewYearSchedule.FireworksSecondsLeft(new DateTime(2027, 1, 1, 0, 1, 0)));
    }

    [Fact]
    public void FireworksDoNotRunOnOtherDays()
    {
        Assert.Equal(0, NewYearSchedule.FireworksSecondsLeft(new DateTime(2026, 12, 31, 23, 59, 30)));
        Assert.Equal(0, NewYearSchedule.FireworksSecondsLeft(new DateTime(2027, 1, 2, 0, 0, 10)));
        Assert.Equal(0, NewYearSchedule.FireworksSecondsLeft(new DateTime(2027, 1, 1, 1, 0, 0)));
    }

    [Fact]
    public void FourGbMachineIsLowEnd()
    {
        var fourGb = 4L * 1024 * 1024 * 1024;
        Assert.True(NewYearSchedule.IsLowEnd(fourGb, 8));
    }

    [Fact]
    public void LargeMachineIsNotLowEnd()
    {
        var sixteenGb = 16L * 1024 * 1024 * 1024;
        Assert.False(NewYearSchedule.IsLowEnd(sixteenGb, 8));
    }
}
