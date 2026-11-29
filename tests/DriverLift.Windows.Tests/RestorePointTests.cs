namespace DriverLift.Windows.Tests;

public class RestorePointTests
{
    private static readonly RestorePointInfo[] _existing =
    [
        new(1, "clean", new DateTimeOffset(2026, 11, 29, 3, 39, 41, TimeSpan.Zero)),
        new(2, "DriverLift VM test 1", null),
        new(4, "DriverLift VM test 1", null),
    ];

    [Fact]
    public void NumberAboveEveryExistingPointIsNew()
    {
        Assert.Null(RestorePoint.FindReused(5, _existing));
    }

    [Fact]
    public void FirstPointEverIsNew()
    {
        Assert.Null(RestorePoint.FindReused(1, []));
    }

    [Fact]
    public void ExistingNumberIsReused()
    {
        // As seen in the VM: a point from the last 24 hours, and SRSetRestorePointW returned its number.
        var reused = RestorePoint.FindReused(1, _existing);
        Assert.NotNull(reused);
        Assert.Equal("clean", reused.Description);
        Assert.Equal(_existing[0].CreationTime, reused.CreationTime);
    }

    [Fact]
    public void NumberNotAboveTheNewestIsReusedEvenWhenNotListed()
    {
        // A gap (3 was never listed) must not make an old number look new.
        var reused = RestorePoint.FindReused(3, _existing);
        Assert.NotNull(reused);
        Assert.Equal(3, reused.SequenceNumber);
        Assert.Null(reused.CreationTime);
    }

    [Fact]
    public void ParsesCimDateTime()
    {
        // "-000" is the UTC offset in minutes; the value is a real point's time from the VM.
        Assert.Equal(
            new DateTimeOffset(2026, 11, 29, 17, 26, 13, TimeSpan.Zero).AddTicks(1_380_370),
            RestorePoint.ParseCimTime("20261129172613.138037-000"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a date")]
    public void BadCimDateTimeIsNull(string? value)
    {
        Assert.Null(RestorePoint.ParseCimTime(value));
    }

    [Fact]
    public void EndRefusesAPointThisRunDidNotCreate()
    {
        Assert.Throws<ArgumentException>(() => RestorePoint.End(new RestorePointHandle(1, CreatedHere: false)));
    }
}
