using OvenTracker.Meter.Ble;

namespace OvenTracker.Meter;

/// <summary>
/// An EEVblog 121GW over Bluetooth LE, with a type K thermocouple in its temperature mode. It needn't be paired:
/// on Windows it's found by scanning (WinRT), or from Windows' device list when it's paired; on Linux it goes
/// through BlueZ, which finds a known device faster. It finds a 121GW by itself.
/// </summary>
public sealed class Eevblog121GwDriver : IMeterDriver
{
    public const string DriverName = "121gw";

    /// <summary>The 121GW's auto power-off from the factory: 30 minutes (its manual, as relayed by the dmm-tools write-up).</summary>
    public static readonly TimeSpan DefaultAutoPowerOff = TimeSpan.FromMinutes(30);

    public string Name => DriverName;
    public bool HasBattery => true;
    public string Description => "EEVblog 121GW over Bluetooth LE";

    public string ResourceHelp => "a Bluetooth LE meter, by address or name, e.g. ble:C4:BE:84:12:34:56 or ble:121GW; found by itself if left out";

    public string NotFoundHelp =>
        OperatingSystem.IsWindows()
            ? BleLinks.HasWinRt
                ? "Check the meter is on, with Bluetooth on (BT shows on its display; holding the 1ms PEAK button turns Bluetooth on or off), in range, " +
                  "and not connected to another app (the meter stops advertising while EEVblog's app holds it). " +
                  "It needn't be paired, but Bluetooth must be on in Windows settings." +
                  (BleLinks.ScanError is { } e ? $" The scan failed: {e}" : "")
                : "Check the meter is on, with Bluetooth on (BT shows on its display; holding the 1ms PEAK button turns Bluetooth on or off), " +
                  "and that it's paired in Windows Bluetooth settings (Add device, Bluetooth, then choose 121GW)."
        : OperatingSystem.IsLinux()
            ? "Check the meter is on, with Bluetooth on (BT shows on its display; holding the 1ms PEAK button turns Bluetooth on or off), " +
              "and that BlueZ is running (sudo systemctl enable --now bluetooth). Making it known speeds things up: " +
              "bluetoothctl, then scan on, wait for 121GW, then trust <address>."
        : BleLinks.NotSupportedHelp;

    public string NotTemperatureHelp => "Turn the dial to temperature with the thermocouple plugged in, and turn off HOLD, REL and MIN/MAX.";

    /// <summary>
    /// The 121GW reports whether auto power-off is armed (the APO icon, in every packet), so the app warns only when it is.
    /// The setup item shows as APO.oN or APO.oF. The button presses below weren't checked against the manual. APO.oF
    /// doesn't last: on a real 121GW, switching it off and on turned auto power-off back on.
    /// </summary>
    public AutoPowerOff AutoPowerOff { get; } = new(
        DefaultAutoPowerOff,
        [
            "Press SETUP on the meter to enter its setup menu.",
            "Step through the items until the display shows APO.oN.",
            "Change it to APO.oF, then leave setup.",
            "Do this each time the meter is switched on: switching it off turns auto power-off back on (seen on a real 121GW).",
            "If that doesn't work on your meter, see the auto power-off section of the 121GW manual. Logging to the SD card also keeps it on.",
        ],
        "EEVblog 121GW manual, auto power-off (as relayed by the dmm-tools 121GW write-up; the steps weren't checked against the manual)",
        HowToWake: "turn the dial, or press a button, then turn Bluetooth on again if BT isn't shown");

    public ProbeResult? Open(MeterRequest request)
    {
        if (!BleLinks.IsSupported) return new ProbeResult(request.Resource ?? "ble", null, BleLinks.NotSupportedHelp);
        if (request.Resource is { } given)
        {
            if (Check(given) is { } problem) return new ProbeResult(given, null, problem);
            if (Resolve(ResourceSpec.Parse(given)!.Address) is not { } device)
                return new ProbeResult(given, null, $"{BleLinks.NoDevice} called or at \"{ResourceSpec.Parse(given)!.Address}\". {NotFoundHelp}");
            request.Progress?.Invoke($"{device.Name} {device.Address}");
            return Probe(device, keepOpen: true);
        }

        // The meter that answered last time, then the paired 121GWs, then each one a scan finds: the scan takes a
        // few seconds, so it waits until those haven't answered.
        var tried = new HashSet<string>();
        var order = new List<BleDevice>();
        if (request.Preferred is { } pref && ResourceSpec.Parse(pref) is { Transport: Transport.Ble } ps && Resolve(ps.Address) is { } last) order.Add(last);
        order.AddRange(Paired121Gws());
        if (TryEach(order) is { } found) return found;
        if (!BleLinks.CanScan) return null;
        request.Progress?.Invoke("a 121GW nearby (scanning for a few seconds)");
        return TryEach(BleLinks.Scan().Where(Is121Gw));

        ProbeResult? TryEach(IEnumerable<BleDevice> devices)
        {
            foreach (var d in devices)
            {
                if (!tried.Add(d.Address)) continue;
                request.Progress?.Invoke($"{d.Name} {d.Address} (Bluetooth LE can take a few seconds)");
                var r = Probe(d, keepOpen: true);
                if (r.Meter is not null) return r;
            }
            return null;
        }
    }

    static bool Is121Gw(BleDevice d) => d.Name.StartsWith(Gw121Protocol.AdvertisedName, StringComparison.OrdinalIgnoreCase);

    static IEnumerable<BleDevice> Paired121Gws() => BleLinks.List().Where(Is121Gw);

    /// <summary>A device by address, or by name (a 121GW's name): a paired one, or one a scan finds.</summary>
    static BleDevice? Resolve(string what)
    {
        var devices = BleLinks.List();
        if (BleLinks.NormalizeAddress(what) is { } address)
            return devices.FirstOrDefault(d => d.Address == address) ?? new BleDevice(Gw121Protocol.AdvertisedName, address);
        return Named(devices, what) ?? (BleLinks.CanScan ? Named(BleLinks.Scan(), what) : null);

        static BleDevice? Named(IReadOnlyList<BleDevice> list, string name) =>
            list.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(d => d.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<MeterCandidate> Discover() =>
        BleLinks.ForListing().OrderBy(d => !Is121Gw(d))
            .Select(d => new MeterCandidate("ble:" + d.Address, d.Name, BleLinks.Note(d, Is121Gw(d), "121GW"), Is121Gw(d), "Bluetooth LE")).ToList();

    public ProbeResult Probe(string resource)
    {
        if (!BleLinks.IsSupported) return new ProbeResult(resource, null, BleLinks.NotSupportedHelp);
        if (Check(resource) is { } problem) return new ProbeResult(resource, null, problem);
        var device = Resolve(ResourceSpec.Parse(resource)!.Address);
        return device is null ? new ProbeResult(resource, null, $"{BleLinks.NoDevice} by that name") : Probe(device, keepOpen: false);
    }

    /// <summary>Why a resource can't be a 121GW's, or null if it can: it connects only by Bluetooth LE.</summary>
    public static string? Check(string resource) => ResourceSpec.Parse(resource) switch
    {
        { Transport: Transport.Ble } => null,
        null => $"\"{resource}\" isn't a Bluetooth LE address the app understands (e.g. ble:C4:BE:84:12:34:56 or ble:121GW).",
        { Transport: var t } => $"the 121GW connects by Bluetooth LE (ble:<address>), not {ResourceSpec.Describe(t)}.",
    };

    static ProbeResult Probe(BleDevice device, bool keepOpen)
    {
        var meter = new Eevblog121GwMeter(BleLinks.For(device.Address, Gw121Protocol.Service, Gw121Protocol.Characteristic));
        try
        {
            var id = meter.Connect();
            if (keepOpen) return new ProbeResult(meter.Location, id, null, meter);
            meter.Dispose();
            return new ProbeResult(meter.Location, id, null);
        }
        catch (Exception ex)
        {
            meter.Dispose();
            return new ProbeResult(meter.Location, null, ex is TimeoutException ? "no data (is Bluetooth on? BT shows on the display)" : ex.Message);
        }
    }
}
