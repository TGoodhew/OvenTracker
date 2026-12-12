#if WINDOWS
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace OvenTracker.Meter.Ble;

/// <summary>
/// A GATT characteristic on a Bluetooth LE device, through Windows' WinRT Bluetooth API: it connects by address and
/// needs no pairing. That matters for meters that don't bond, such as the EEVblog 121GW: Windows can "pair" one
/// without encryption, but then makes no device for it, which the Win32 GATT API (<see cref="WindowsGattLink"/>)
/// needs. The meter must be on and advertising, and not held by another app (the 121GW stops advertising while
/// its own Windows app is connected).
/// </summary>
public sealed class WinRtBleLink(string address, Guid service, Guid characteristic, Guid? write = null) : IBleLink
{
    /// <summary>How long connecting and finding the meter's service may take before giving up.</summary>
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    /// <summary>How long to watch for the meter's advertisements when Windows doesn't know the address yet.</summary>
    static readonly TimeSpan FindTimeout = TimeSpan.FromSeconds(10);

    BluetoothLEDevice? device;
    GattSession? session;
    GattDeviceService? gattService;
    GattCharacteristic? notify;
    GattCharacteristic? writeCharacteristic;
    Action<byte[]>? received;

    public string Address => address;

    public void Open(Action<byte[]> onData)
    {
        Dispose();
        received = onData;
        var raw = ToUlong(address);
        try
        {
            device = Wait(BluetoothLEDevice.FromBluetoothAddressAsync(raw), "find the Bluetooth LE device");
            if (device is null && WinRtBleScan.WaitFor(raw, FindTimeout))
                device = Wait(BluetoothLEDevice.FromBluetoothAddressAsync(raw), "find the Bluetooth LE device");
            if (device is null)
                throw new MeterException($"No Bluetooth LE device {address} is advertising nearby. Check it's on, in range, and not connected to another app (the meter stops advertising while one holds it).");

            // Keeps the link up between notifications: without it, Windows may drop an unpaired device's connection.
            session = Wait(GattSession.FromDeviceIdAsync(device.BluetoothDeviceId), "open a session with the meter");
            if (session is not null) session.MaintainConnection = true;

            var services = Wait(device.GetGattServicesForUuidAsync(service, BluetoothCacheMode.Uncached), "connect to the meter");
            if (services.Status != GattCommunicationStatus.Success)
                throw new MeterException($"Couldn't connect to the Bluetooth LE device {address} ({Describe(services.Status)}). Check it's on and in range.");
            if (services.Services.Count == 0) throw new MeterException($"The device {address} doesn't offer the meter's GATT service.");
            gattService = services.Services[0];
            foreach (var other in services.Services.Skip(1)) other.Dispose();

            notify = Characteristic(characteristic) ?? throw new MeterException($"The device {address} doesn't have the meter's GATT characteristic.");
            if (write is { } w)
                writeCharacteristic = Characteristic(w) ?? throw new MeterException($"The device {address} doesn't have the meter's command characteristic.");

            // Indications if the characteristic has them and not notifications, as the Win32 link and bleak do.
            var props = notify.CharacteristicProperties;
            var mode = props.HasFlag(GattCharacteristicProperties.Notify) || !props.HasFlag(GattCharacteristicProperties.Indicate)
                ? GattClientCharacteristicConfigurationDescriptorValue.Notify
                : GattClientCharacteristicConfigurationDescriptorValue.Indicate;
            notify.ValueChanged += OnValueChanged;
            var status = Wait(notify.WriteClientCharacteristicConfigurationDescriptorAsync(mode), "subscribe to the meter");
            if (status != GattCommunicationStatus.Success)
                throw new MeterException($"Couldn't subscribe to the meter over Bluetooth LE ({Describe(status)}).");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    GattCharacteristic? Characteristic(Guid uuid)
    {
        var result = Wait(gattService!.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached), "list the meter's characteristics");
        if (result.Status != GattCommunicationStatus.Success)
            throw new MeterException($"Couldn't list the meter's characteristics over Bluetooth LE ({Describe(result.Status)}).");
        return result.Characteristics.Count > 0 ? result.Characteristics[0] : null;
    }

    /// <summary>Writes to the command characteristic: without a response when it allows that (as the meters' own apps do).</summary>
    public void Write(byte[] data)
    {
        if (writeCharacteristic is not { } wc) throw new MeterException("The Bluetooth LE link isn't open for writing.");
        using var writer = new DataWriter();
        writer.WriteBytes(data);
        var option = wc.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse
            : GattWriteOption.WriteWithResponse;
        var status = Wait(wc.WriteValueAsync(writer.DetachBuffer(), option), "send the meter a command");
        if (status != GattCommunicationStatus.Success)
            throw new MeterException($"Couldn't send the meter a command over Bluetooth LE ({Describe(status)}).");
    }

    void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            var buffer = args.CharacteristicValue;
            var data = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(data);
            received?.Invoke(data);
        }
        catch { /* never throw back into Windows */ }
    }

    public void Dispose()
    {
        if (notify is { } n)
        {
            n.ValueChanged -= OnValueChanged;
            // Best effort: the meter may already be gone, and closing the device ends the subscription anyway.
            try { n.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.None).AsTask().Wait(TimeSpan.FromSeconds(2)); }
            catch { }
        }
        notify = null;
        writeCharacteristic = null;
        gattService?.Dispose();
        gattService = null;
        session?.Dispose();
        session = null;
        device?.Dispose();
        device = null;
    }

    static string Describe(GattCommunicationStatus status) => status switch
    {
        GattCommunicationStatus.Unreachable => "it didn't answer",
        GattCommunicationStatus.AccessDenied => "access denied",
        GattCommunicationStatus.ProtocolError => "a protocol error",
        _ => status.ToString(),
    };

    static T Wait<T>(IAsyncOperation<T> operation, string what)
    {
        var task = operation.AsTask();
        if (!task.Wait(ConnectTimeout))
        {
            operation.Cancel();
            throw new TimeoutException($"Couldn't {what} over Bluetooth LE within {ConnectTimeout.TotalSeconds:0} seconds.");
        }
        return task.Result;
    }

    /// <summary>"C4:BE:84:12:34:56" as the number WinRT takes.</summary>
    internal static ulong ToUlong(string address) =>
        Convert.ToUInt64((BleLinks.NormalizeAddress(address) ?? throw new MeterException($"\"{address}\" isn't a Bluetooth address.")).Replace(":", ""), 16);
}

/// <summary>Scans for Bluetooth LE advertisements through WinRT: the devices nearby, paired or not.</summary>
public static class WinRtBleScan
{
    /// <summary>The devices advertising during a scan of <paramref name="duration"/>, with the names they gave (some give none).</summary>
    public static IReadOnlyList<BleDevice> Scan(TimeSpan duration)
    {
        var names = new Dictionary<ulong, string>();
        Watch(duration, (address, name) =>
        {
            lock (names)
                if (!names.TryGetValue(address, out var known) || (known.Length == 0 && name.Length > 0)) names[address] = name;
            return false;
        });
        lock (names) return names.Select(n => new BleDevice(n.Value, FromUlong(n.Key))).ToList();
    }

    /// <summary>Watches until the device at <paramref name="address"/> advertises, or <paramref name="timeout"/> passes.</summary>
    public static bool WaitFor(ulong address, TimeSpan timeout) => Watch(timeout, (a, _) => a == address);

    /// <summary>Runs a watcher until <paramref name="seen"/> says stop or the time is up. True if it said stop.</summary>
    static bool Watch(TimeSpan duration, Func<ulong, string, bool> seen)
    {
        // Active scanning asks for scan responses too, where many devices (the 121GW among them) put their names.
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        // Not disposed: the watcher can still raise Stopped after this returns.
        var done = new ManualResetEventSlim();
        var found = false;
        string? error = null;
        watcher.Received += (_, e) =>
        {
            if (seen(e.BluetoothAddress, e.Advertisement.LocalName ?? "")) { found = true; done.Set(); }
        };
        watcher.Stopped += (_, e) =>
        {
            if (e.Error != BluetoothError.Success) error = e.Error.ToString();
            done.Set();
        };
        try
        {
            watcher.Start();
            done.Wait(duration);
        }
        catch (Exception ex) when (ex is not MeterException)
        {
            // Without a radio, or with Bluetooth off or refused, WinRT throws whatever its HRESULT maps to.
            throw new MeterException($"Couldn't scan for Bluetooth LE devices: {ex.Message.Trim()} Check Bluetooth is on in Windows settings.");
        }
        finally
        {
            if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
        }
        if (error is not null && !found)
            throw new MeterException($"Couldn't scan for Bluetooth LE devices ({error}). Check Bluetooth is on in Windows settings.");
        return found;
    }

    internal static string FromUlong(ulong address) =>
        string.Join(':', Enumerable.Range(0, 6).Select(i => ((byte)(address >> (8 * (5 - i)))).ToString("X2")));
}
#endif
