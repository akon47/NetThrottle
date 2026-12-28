using System.Globalization;
using NetThrottle.App.Common;
using NetThrottle.App.ViewModels;
using NetThrottle.Core.Models;

namespace NetThrottle.Tests;

public sealed class ViewModelTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public ViewModelTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        DisplayUnits.Instance.UseMegabits = false;
    }

    [Theory]
    [InlineData("800", 100_000, "800")]
    [InlineData(" 1,000 ", 125_000, "1000")]
    [InlineData("", 0, "")]
    [InlineData("0", 0, "")]
    [InlineData("0.001", 1, "0.008")]
    public void Limit_IsReadAsTyped(string typed, long bytes, string shown)
    {
        var row = new RuleViewModel(new ThrottleRule { ProcessName = "a.exe" }) { DownloadLimitText = typed };
        Assert.Equal(bytes, row.Model.DownloadBytesPerSec);
        Assert.Equal(shown, row.DownloadLimitText);
        Assert.Equal(bytes > 0, row.HasLimit);
    }

    [Theory]
    [InlineData("fast")]
    [InlineData("-5")]
    [InlineData("NaN")]
    [InlineData("∞")]
    public void Limit_ThatIsNoNumber_ChangesNothing(string typed)
    {
        var row = new RuleViewModel(new ThrottleRule { ProcessName = "a.exe", UploadBytesPerSec = 1250 });
        int changes = 0;
        row.Changed += () => changes++;
        row.UploadLimitText = typed;
        Assert.Equal(1250, row.Model.UploadBytesPerSec);
        Assert.Equal("10", row.UploadLimitText);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Limit_FollowsTheUnit()
    {
        var row = new RuleViewModel(new ThrottleRule { ProcessName = "a.exe", DownloadBytesPerSec = 1_250_000 });
        Assert.Equal("10000", row.DownloadLimitText);
        DisplayUnits.Instance.UseMegabits = true;
        Assert.Equal("10", row.DownloadLimitText);
        row.DownloadLimitText = "2.5";
        Assert.Equal(312_500, row.Model.DownloadBytesPerSec);
    }

    [Fact]
    public void Limit_HugeNumber_DoesNotOverflow()
    {
        var row = new RuleViewModel(new ThrottleRule { ProcessName = "a.exe" }) { DownloadLimitText = "1e300" };
        Assert.Equal(1_000_000_000_000, row.Model.DownloadBytesPerSec);
    }
}
