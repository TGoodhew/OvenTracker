namespace OvenTracker.Meter.Ble;

/// <summary>A Bluetooth LE device the system knows, or one seen advertising in a scan.</summary>
/// <param name="Address">Its Bluetooth address, e.g. "C4:BE:84:12:34:56".</param>
/// <param name="Nearby">Seen advertising in a scan, rather than paired (or known to BlueZ).</param>
public sealed record BleDevice(string Name, string Address, bool Nearby = false);

/// <summary>
/// A subscription to one GATT characteristic of a Bluetooth LE device: the bytes of each notification or
/// indication arrive through the callback given to <see cref="Open"/>, on another thread. Tests use a fake.
/// </summary>
public interface IBleLink : IDisposable
{
    string Address { get; }

    /// <summary>Connects, and subscribes to the characteristic (indications if it has them, otherwise notifications).</summary>
    void Open(Action<byte[]> received);

    /// <summary>
    /// Sends bytes to the device's command characteristic (the one given to <see cref="BleLinks.For"/> as
    /// <c>write</c>), after <see cref="Open"/>: for a meter that answers requests, such as the UT60BT. A meter that
    /// only streams (the 121GW) never calls it.
    /// </summary>
    void Write(byte[] data) => throw new NotSupportedException("This Bluetooth LE link has no characteristic to write to.");
}

/// <summary>
/// Bluetooth LE on this system: on Windows, the Win32 GATT API for bonded devices and WinRT for the rest (devices
/// that are only nearby, or "paired" without bonding, as the 121GW is); Linux through BlueZ; not macOS yet.
/// </summary>
public static class BleLinks
{
    /// <summary>How long a scan for devices takes.</summary>
    public static readonly TimeSpan ScanDuration = TimeSpan.FromSeconds(5);

    /// <summary>How long a scan's result is used again, so the drivers that list Bluetooth LE meters share one scan.</summary>
    static readonly TimeSpan ScanReuse = TimeSpan.FromSeconds(30);

    static readonly Lock scanLock = new();
    static (DateTime At, IReadOnlyList<BleDevice> Devices)? lastScan;

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>
    /// Whether this build has the WinRT Bluetooth API: a Windows build does (it targets Windows 10 or later), a
    /// plain .NET build run on Windows doesn't, and then only paired, bonded devices can be reached.
    /// </summary>
    public static bool HasWinRt =>
#if WINDOWS
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
#else
        false;
#endif

    /// <summary>Whether <see cref="Scan"/> can find devices that aren't known yet: through BlueZ, or WinRT.</summary>
    public static bool CanScan => OperatingSystem.IsLinux() || HasWinRt;

    public static string NotSupportedHelp => "Bluetooth LE meters work on Windows and Linux; not on this system yet.";

    /// <summary>Why the last scan failed, in words for people; null if it worked (or there hasn't been one).</summary>
    public static string? ScanError { get; private set; }

    /// <summary>
    /// The Bluetooth LE devices the system knows, by name: paired ones on Windows; on Linux, those BlueZ knows
    /// (paired, or seen in a scan). Empty where Bluetooth LE isn't supported or can't be reached.
    /// </summary>
    public static IReadOnlyList<BleDevice> List() =>
        OperatingSystem.IsWindows() ? WindowsGattLink.PairedDevices()
        : OperatingSystem.IsLinux() ? BlueZLink.KnownDevices()
        : [];

    /// <summary>
    /// Looks for devices that aren't known yet, for a few seconds: on Linux through BlueZ; on Windows, the paired
    /// devices and those advertising nearby (WinRT). Without WinRT it's the same as <see cref="List"/>. A scan in
    /// the last half-minute is used again.
    /// </summary>
    public static IReadOnlyList<BleDevice> Scan()
    {
        if (!CanScan) return List();
        lock (scanLock)
        {
            if (lastScan is { } s && DateTime.UtcNow - s.At < ScanReuse) return s.Devices;
            var devices = OperatingSystem.IsLinux() ? BlueZLink.ScanDevices() : Combine(List(), ScanNearby());
            lastScan = (DateTime.UtcNow, devices);
            return devices;
        }
    }

    /// <summary>Forgets the last scan, so the next <see cref="Scan"/> scans again: after a meter didn't answer, say.</summary>
    public static void ForgetScan()
    {
        lock (scanLock) lastScan = null;
    }

    static IReadOnlyList<BleDevice> ScanNearby()
    {
#if WINDOWS
        try
        {
            var found = WinRtBleScan.Scan(ScanDuration);
            ScanError = null;
            return found;
        }
        catch (MeterException ex)
        {
            ScanError = ex.Message;
            return [];
        }
#else
        return [];
#endif
    }

    /// <summary>
    /// The paired devices, then those seen nearby that aren't paired (marked <see cref="BleDevice.Nearby"/>). A
    /// paired device's name is kept; a nameless one takes the name it advertised.
    /// </summary>
    public static IReadOnlyList<BleDevice> Combine(IReadOnlyList<BleDevice> paired, IReadOnlyList<BleDevice> nearby)
    {
        var seen = nearby.Where(d => NormalizeAddress(d.Address) is not null)
            .GroupBy(d => NormalizeAddress(d.Address)!)
            .ToDictionary(g => g.Key, g => g.Select(d => d.Name).FirstOrDefault(n => n.Length > 0) ?? "");
        var list = paired.DistinctBy(d => d.Address)
            .Select(d => d.Name.Length == 0 && seen.TryGetValue(d.Address, out var n) ? d with { Name = n } : d)
            .ToList();
        var known = list.Select(d => d.Address).ToHashSet();
        list.AddRange(seen.Where(s => !known.Contains(s.Key)).Select(s => new BleDevice(s.Value, s.Key, Nearby: true)));
        return list;
    }

    /// <summary>
    /// The devices for a list of meters to choose from: with WinRT, the paired ones and those advertising nearby
    /// that give a name; otherwise those of <see cref="List"/>.
    /// </summary>
    public static IReadOnlyList<BleDevice> ForListing() =>
        HasWinRt ? Scan().Where(d => !d.Nearby || d.Name.Length > 0).ToList() : List();

    /// <summary>What a list of meters says about a device: "paired 121GW", "121GW nearby", "Bluetooth LE device nearby"...</summary>
    public static string Note(BleDevice device, bool isTheMeter, string meter)
    {
        var what = isTheMeter ? meter : "Bluetooth LE device";
        return device.Nearby ? $"{what} nearby" : $"paired {what}";
    }

    /// <summary>"no Bluetooth LE device", with "paired" where only paired devices can be found.</summary>
    public static string NoDevice => CanScan ? "no Bluetooth LE device" : "no paired Bluetooth LE device";

    /// <summary>
    /// The link to a device's <paramref name="characteristic"/> (notified) in <paramref name="service"/>, and, if
    /// given, the <paramref name="write"/> characteristic in the same service that <see cref="IBleLink.Write"/> uses.
    /// </summary>
    public static IBleLink For(string address, Guid service, Guid characteristic, Guid? write = null) =>
        OperatingSystem.IsWindows() ? new WindowsBleLink(address, service, characteristic, write)
        : OperatingSystem.IsLinux() ? new BlueZLink(address, service, characteristic, write)
        : throw new MeterException(NotSupportedHelp);

    /// <summary>
    /// Whether a Windows link uses the Win32 GATT API: when Windows has the service's device (it's bonded), or
    /// when there's no WinRT to fall back on (its error then says to pair). Otherwise WinRT.
    /// </summary>
    internal static bool UseWin32(bool hasService, bool hasWinRt) => hasService || !hasWinRt;

    /// <summary>"c4be84123456", "C4:BE:84:12:34:56" or "C4-BE-84-12-34-56" as "C4:BE:84:12:34:56". Null if it isn't one.</summary>
    public static string? NormalizeAddress(string text)
    {
        var hex = new string(text.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        var clean = text.Trim().Replace(":", "").Replace("-", "");
        if (hex.Length != 12 || clean.Length != 12) return null;
        return string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }
}

/// <summary>
/// A Bluetooth LE link on Windows, which picks its way in each time it opens: the Win32 GATT API when Windows has
/// made a device for the meter's service (it's paired and bonded), otherwise WinRT, which needs no pairing.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
sealed class WindowsBleLink(string address, Guid service, Guid characteristic, Guid? write) : IBleLink
{
    IBleLink? inner;

    public string Address => address;

    public void Open(Action<byte[]> received)
    {
        inner?.Dispose();
        inner = BleLinks.UseWin32(WindowsGattLink.HasService(address, service), BleLinks.HasWinRt)
            ? new WindowsGattLink(address, service, characteristic, write)
            : NewWinRt();
        inner.Open(received);
    }

    IBleLink NewWinRt() =>
#if WINDOWS
        new WinRtBleLink(address, service, characteristic, write);
#else
        throw new InvalidOperationException("No WinRT in this build.");
#endif

    public void Write(byte[] data) => (inner ?? throw new MeterException("The Bluetooth LE link isn't open for writing.")).Write(data);

    public void Dispose()
    {
        inner?.Dispose();
        inner = null;
    }
}
