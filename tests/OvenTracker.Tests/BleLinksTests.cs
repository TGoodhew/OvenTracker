using OvenTracker.Meter;
using OvenTracker.Meter.Ble;

namespace OvenTracker.Tests;

/// <summary>How the Bluetooth LE devices paired and seen nearby are put together, and which Windows link opens one.</summary>
public class BleLinksTests
{
    [Fact]
    public void PairedDevicesComeFirstAndNearbyOnesAreAddedOnce()
    {
        var paired = new[] { new BleDevice("M720 Triathlon", "E3:80:76:42:15:D2"), new BleDevice("", "80:07:94:92:54:70") };
        var nearby = new[]
        {
            new BleDevice("", "6C:5C:B1:CE:9F:9B"),        // the advertisement, before the scan response with the name
            new BleDevice("121GW", "6c5cb1ce9f9b"),        // the same device, its address written another way
            new BleDevice("Tony's S24+", "80:07:94:92:54:70"), // paired, so not added again: it lends its name
            new BleDevice("M720", "E3:80:76:42:15:D2"),    // paired with a name, which is kept
            new BleDevice("junk", "not an address"),
        };

        var all = BleLinks.Combine(paired, nearby);

        Assert.Equal(
            [
                new BleDevice("M720 Triathlon", "E3:80:76:42:15:D2"),
                new BleDevice("Tony's S24+", "80:07:94:92:54:70"),
                new BleDevice("121GW", "6C:5C:B1:CE:9F:9B", Nearby: true),
            ],
            all);
    }

    [Fact]
    public void ListsSayWhetherADeviceIsPairedOrNearby()
    {
        Assert.Equal("paired 121GW", BleLinks.Note(new BleDevice("121GW", "6C:5C:B1:CE:9F:9B"), true, "121GW"));
        Assert.Equal("121GW nearby", BleLinks.Note(new BleDevice("121GW", "6C:5C:B1:CE:9F:9B", Nearby: true), true, "121GW"));
        Assert.Equal("Bluetooth LE device nearby", BleLinks.Note(new BleDevice("Govee", "C5:75:C0:00:00:01", Nearby: true), false, "121GW"));
        Assert.Equal("paired Bluetooth LE device", BleLinks.Note(new BleDevice("M720", "E3:80:76:42:15:D2"), false, "UT60BT"));
    }

    [Theory]
    [InlineData(true, true, true)]   // bonded: Windows made the service's device, so the Win32 GATT API as before
    [InlineData(true, false, true)]
    [InlineData(false, true, false)] // not bonded (the 121GW), or only nearby: WinRT
    [InlineData(false, false, true)] // no WinRT in this build: the Win32 link, whose error says to pair it
    public void WindowsUsesWin32ForBondedDevicesAndWinRtForTheRest(bool hasService, bool hasWinRt, bool win32) =>
        Assert.Equal(win32, BleLinks.UseWin32(hasService, hasWinRt));

    [Fact]
    public void AWindowsBuildHasWinRtAndCanScan()
    {
        // The Windows build targets Windows 10 2004 or later (Directory.Build.props); a Linux build has no WinRT.
        Assert.Equal(OperatingSystem.IsWindows(), BleLinks.HasWinRt);
        Assert.Equal(OperatingSystem.IsWindows() || OperatingSystem.IsLinux(), BleLinks.CanScan);
        Assert.Equal("no Bluetooth LE device", BleLinks.NoDevice);
    }

#if WINDOWS
    [Theory]
    [InlineData("6C:5C:B1:CE:9F:9B", 0x6C5CB1CE9F9BUL)]
    [InlineData("00:00:00:00:00:01", 1UL)]
    public void AddressesGoToAndFromWinRtsNumbers(string address, ulong number)
    {
        Assert.Equal(number, WinRtBleLink.ToUlong(address));
        Assert.Equal(address, WinRtBleScan.FromUlong(number));
    }
#endif

    [Fact]
    public void WithoutPairingTheHelpSaysSoOnWindows()
    {
        if (!BleLinks.HasWinRt) return;
        Assert.Contains("needn't be paired", MeterDrivers.Find("121gw")!.NotFoundHelp);
        Assert.Contains("needn't be paired", MeterDrivers.Find("ut60bt")!.NotFoundHelp);
        Assert.Contains("EEVblog's app", MeterDrivers.Find("121gw")!.NotFoundHelp);
    }
}
