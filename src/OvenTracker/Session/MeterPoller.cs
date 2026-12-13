using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using OvenTracker.Meter;

namespace OvenTracker.Session;

public enum LinkState { Connecting, Connected, Reconnecting, Stopped }

/// <summary>
/// Reads the meter on its own thread, at a steady interval, and survives the link dropping (a
/// Bluetooth link will): it reconnects and carries on, and the gap simply has no readings in it.
/// </summary>
public sealed class MeterPoller : IDisposable
{
    readonly ITemperatureMeter meter;
    readonly TimeSpan interval;
    readonly double speed;
    readonly Channel<MeterReading> readings = Channel.CreateUnbounded<MeterReading>(new UnboundedChannelOptions { SingleReader = true });
    readonly ConcurrentQueue<Action<ITemperatureMeter>> commands = new();
    readonly CancellationTokenSource cts = new();
    readonly Stopwatch clock = new();
    TimeSpan? lastGoodAt;
    TimeSpan lastLinkAttempt;
    long attempts, attemptAtLastGood = -1, attemptAtLastLink;
    int quietReconnects; // reconnect attempts since the last good reading, made because the meter went quiet
    Thread? thread;

    /// <summary>
    /// How long the meter can be quiet before the poller reconnects, then how long it waits before each attempt after
    /// that while the meter stays quiet (the last applies from then on): 15 s, 30 s, 1 min, then every 2 min. The app
    /// can't tell a stalled link from a meter that has switched itself off, so a stall costs about 15 s, and a meter
    /// that's off isn't reconnected over and over. Until the first attempt, the poller keeps asking at the normal
    /// rate, so a meter woken within 15 s carries on at once. Once a good reading comes, it starts again from the
    /// first. In the meter's time, so the simulator's speed-up applies.
    /// </summary>
    public IReadOnlyList<TimeSpan> QuietReconnectWaits { get; init; } =
        [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)];

    /// <summary>The wait before quiet reconnect attempt number <paramref name="made"/> + 1, after <paramref name="made"/> of them.</summary>
    public static TimeSpan QuietWait(IReadOnlyList<TimeSpan> waits, int made) => waits[Math.Clamp(made, 0, waits.Count - 1)];

    /// <summary>How many reconnect attempts the poller has made since the last good reading because the meter went quiet.</summary>
    public int QuietReconnects => quietReconnects;

    /// <summary>
    /// Time passed in the meter's own terms since a moment: real time for a real meter; for the simulator,
    /// the number of reads since then times the interval, which is its clock (the timer can't keep up with
    /// a large speed-up, so real time × speed would overstate it).
    /// </summary>
    TimeSpan MeterTimeSince(TimeSpan realThen, long attemptThen) =>
        speed > 1 ? interval * (attempts - attemptThen) : clock.Elapsed - realThen;

    /// <param name="speed">Real-time speed-up, for the simulator only.</param>
    public MeterPoller(ITemperatureMeter meter, TimeSpan interval, double speed = 1, bool connected = false)
    {
        this.meter = meter;
        this.interval = interval;
        this.speed = Math.Max(1, speed);
        IsConnected = connected;
        State = connected ? LinkState.Connected : LinkState.Connecting;
    }

    public ChannelReader<MeterReading> Readings => readings.Reader;
    public LinkState State { get; private set; }
    public bool IsConnected { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset? LastErrorAt { get; private set; }
    public double? BatteryPercent { get; private set; }
    public MeterConfig? Config { get; private set; }

    /// <summary>The latest good temperature, in °C.</summary>
    public double? LastCelsius { get; private set; }
    public int Reconnects { get; private set; }
    public long ReadCount { get; private set; }

    /// <summary>
    /// How long since the last reading, in the meter's time (simulated time for the simulator). Zero
    /// until the first reading, and while readings arrive at the normal rate it stays near the interval.
    /// </summary>
    public TimeSpan SilentFor => lastGoodAt is { } g ? MeterTimeSince(g, attemptAtLastGood) : TimeSpan.Zero;

    /// <summary>Battery is checked every this many readings (each minute at the usual interval), and on (re)connecting.</summary>
    public int BatteryEvery { get; init; } = 60;

    bool batteryDue = true;
    bool? lowBatteryFlag;

    /// <summary>Checks the battery at the next reading: after a battery swap, say.</summary>
    public void RequestBattery() => batteryDue = true;

    /// <summary>How many times the battery has been read: a pause waits for a fresh reading before trusting it again.</summary>
    public long BatteryReads { get; private set; }

    /// <summary>
    /// Whether the meter's battery is low: its own flag where it has one (the 121GW), otherwise its level against
    /// <see cref="Ui.BatteryText.LowPercent"/>. Null for a meter that says nothing about a battery.
    /// </summary>
    public bool? LowBattery => lowBatteryFlag ?? (BatteryPercent is { } p ? Ui.BatteryText.IsLow(p) : null);

    public void Start()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "Meter poller" };
        thread.Start();
    }

    public void Enqueue(Action<ITemperatureMeter> command) => commands.Enqueue(command);

    /// <summary>
    /// The thread's body. Nothing may escape it: an exception on a thread of its own ends the process, so a meter
    /// failing while the session stops (a Bluetooth write timing out after Stop, say) would lose the report.
    /// </summary>
    void Loop()
    {
        try { Poll(); }
        catch (Exception ex)
        {
            LastError = ex.Message;
            LastErrorAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            State = LinkState.Stopped;
        }
    }

    void Poll()
    {
        var token = cts.Token;
        var period = TimeSpan.FromTicks((long)(interval.Ticks / speed));
        clock.Start();
        var next = TimeSpan.Zero;
        var failures = 0;

        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!IsConnected)
                {
                    meter.Connect();
                    batteryDue = true; // a meter back from being off may have a new battery
                    IsConnected = true;
                    State = LinkState.Connected;
                    failures = 0;
                }
                while (commands.TryDequeue(out var command))
                {
                    try { command(meter); } catch { /* a beep that fails is not worth losing the link over */ }
                }
                if (batteryDue || ReadCount % BatteryEvery == 0)
                {
                    BatteryPercent = meter.ReadBatteryPercent() ?? BatteryPercent;
                    lowBatteryFlag = meter.ReadLowBattery();
                    batteryDue = false;
                    BatteryReads++;
                }
                attempts++;
                var r = meter.Read();
                ReadCount++;
                failures = 0;
                lastGoodAt = clock.Elapsed;
                attemptAtLastGood = attempts;
                quietReconnects = 0;
                if (r.Status != ReadingStatus.Error) Config = meter.LastConfig;
                if (r is { Status: ReadingStatus.Ok, Celsius: { } c }) LastCelsius = c;
                readings.Writer.TryWrite(r);
            }
            catch (Exception ex)
            {
                // Stopping: whatever the meter was doing when Stop came (a read can block for its whole timeout), it's done.
                if (token.IsCancellationRequested) break;
                failures++;
                LastError = ex.Message;
                LastErrorAt = DateTimeOffset.UtcNow;
                // Quiet for long enough that the link may be gone after all: try it again, less often the longer it lasts.
                var quietTooLong = IsConnected && ex is TimeoutException
                                   && SilentFor >= QuietWait(QuietReconnectWaits, 0)
                                   && MeterTimeSince(lastLinkAttempt, attemptAtLastLink) >= QuietWait(QuietReconnectWaits, quietReconnects);
                var linkDown = !IsConnected
                               || ex is IOException or InvalidOperationException or UnauthorizedAccessException
                               || (ex is not TimeoutException && failures >= 3)
                               || quietTooLong;
                if (linkDown)
                {
                    if (IsConnected) Reconnects++;
                    IsConnected = false;
                    State = LinkState.Reconnecting;
                    lastLinkAttempt = clock.Elapsed;
                    attemptAtLastLink = attempts;
                    try { meter.Disconnect(); } catch { }
                    TimeSpan backoff;
                    if (quietTooLong)
                    {
                        // Reconnect straight away (after a moment for the old link to come down).
                        quietReconnects++;
                        backoff = TimeSpan.FromSeconds(2);
                    }
                    else if (quietReconnects > 0)
                    {
                        // A reconnect after the meter went quiet failed: wait as the quiet schedule says, as a meter
                        // that's switched off fails every time until it's woken.
                        backoff = QuietWait(QuietReconnectWaits, quietReconnects);
                        quietReconnects++;
                    }
                    else
                    {
                        // A meter that doesn't answer is retried soon; a failing link backs off further.
                        backoff = TimeSpan.FromSeconds(Math.Min(ex is TimeoutException ? 2 : 10, 2 * failures));
                    }
                    token.WaitHandle.WaitOne(backoff / speed);
                    next = clock.Elapsed;
                    continue;
                }
            }

            next += period;
            var wait = next - clock.Elapsed;
            if (wait > TimeSpan.Zero) token.WaitHandle.WaitOne(wait);
            else next = clock.Elapsed; // fell behind (slow reply): do not try to catch up in a burst
        }
    }

    public void Stop()
    {
        cts.Cancel();
        thread?.Join(TimeSpan.FromSeconds(5));
        readings.Writer.TryComplete();
    }

    public void Dispose()
    {
        Stop();
        cts.Dispose();
    }
}
