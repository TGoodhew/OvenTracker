using System.Diagnostics;
using OvenTracker.Meter;
using OvenTracker.Session;

namespace OvenTracker.Tests;

/// <summary>
/// Reconnecting when the meter goes quiet (#67): soon after it stops, then less and less often while it stays
/// quiet, as a stalled link and a meter that's switched off look the same.
/// </summary>
public class QuietReconnectTests
{
    static MeterReading Ok() => new(DateTimeOffset.UtcNow, ReadingStatus.Ok, 20, "20.0");

    /// <summary>A link that stalls after a few readings: reads time out until it's connected again.</summary>
    sealed class StallingMeter(int goodReads) : ITemperatureMeter
    {
        int reads;
        bool stalled;
        public int TimedOut, Connects;
        public string Location => "stalling";
        public MeterIdentity Connect() { Connects++; stalled = false; return new("Test", "Stalling", "1", "1"); }
        public void Disconnect() { }

        public MeterReading Read()
        {
            if (++reads == goodReads + 1) stalled = true;
            if (stalled) { TimedOut++; throw new TimeoutException("No reply."); }
            return Ok();
        }

        public void Dispose() { }
    }

    /// <summary>A meter that switches itself off after a few readings, so connecting fails too, until it's woken.</summary>
    sealed class SwitchedOffMeter(int goodReads, int wakeOnConnect) : ITemperatureMeter
    {
        readonly Stopwatch clock = Stopwatch.StartNew();
        int reads;
        public bool Off;
        public readonly List<TimeSpan> ConnectsAt = [];
        public string Location => "off";

        public MeterIdentity Connect()
        {
            ConnectsAt.Add(clock.Elapsed);
            if (ConnectsAt.Count >= wakeOnConnect) Off = false;
            if (Off) throw new TimeoutException("The meter didn't answer.");
            return new("Test", "Off", "1", "1");
        }

        public void Disconnect() { }

        public MeterReading Read()
        {
            if (++reads == goodReads + 1) Off = true;
            if (Off) throw new TimeoutException("No reply.");
            return Ok();
        }

        public void Dispose() { }
    }

    static void RunUntil(MeterPoller poller, Func<bool> done, TimeSpan limit)
    {
        poller.Start();
        var deadline = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < deadline && !done()) Thread.Sleep(5);
        poller.Stop();
    }

    [Fact]
    public void TheWaitsGrowThenStayAtTwoMinutes()
    {
        var waits = new MeterPoller(new StallingMeter(1), TimeSpan.FromSeconds(1)).QuietReconnectWaits;
        Assert.Equal(TimeSpan.FromSeconds(15), MeterPoller.QuietWait(waits, 0));
        Assert.Equal(TimeSpan.FromSeconds(30), MeterPoller.QuietWait(waits, 1));
        Assert.Equal(TimeSpan.FromMinutes(1), MeterPoller.QuietWait(waits, 2));
        Assert.Equal(TimeSpan.FromMinutes(2), MeterPoller.QuietWait(waits, 3));
        Assert.Equal(TimeSpan.FromMinutes(2), MeterPoller.QuietWait(waits, 50));
    }

    [Fact]
    public void AStalledLinkIsReconnectedAfterFifteenSeconds()
    {
        var meter = new StallingMeter(goodReads: 5);
        using var poller = new MeterPoller(meter, TimeSpan.FromSeconds(1), speed: 600, connected: true);
        var readings = 0;
        RunUntil(poller, () => { while (poller.Readings.TryRead(out _)) readings++; return readings >= 20; }, TimeSpan.FromSeconds(20));

        Assert.True(readings >= 20, $"only {readings} readings");
        Assert.Equal(1, poller.Reconnects);
        Assert.Equal(1, meter.Connects);
        Assert.InRange(meter.TimedOut, 14, 16); // about 15 s of readings lost, not 2 min
        Assert.Equal(0, poller.QuietReconnects); // the count starts again once readings come back
    }

    [Fact]
    public void AMeterThatsOffIsTriedLessAndLessOftenAndCarriesOnWhenWoken()
    {
        // At 120× real time. It's woken by the fifth connect, after about 15 + 2 + 30 + 60 + 120 + 120 s.
        const double speed = 120;
        var meter = new SwitchedOffMeter(goodReads: 3, wakeOnConnect: 5);
        using var poller = new MeterPoller(meter, TimeSpan.FromSeconds(1), speed, connected: true);
        var readings = 0;
        RunUntil(poller, () => { while (poller.Readings.TryRead(out _)) readings++; return readings >= 10; }, TimeSpan.FromSeconds(20));

        Assert.True(readings >= 10, $"only {readings} readings");
        Assert.Equal(5, meter.ConnectsAt.Count);
        Assert.Equal(1, poller.Reconnects);
        // In the meter's time, the waits between failed attempts: 30 s, 1 min, 2 min, 2 min.
        var gaps = meter.ConnectsAt.Zip(meter.ConnectsAt.Skip(1), (a, b) => (b - a).TotalSeconds * speed).ToList();
        double[] expected = [30, 60, 120, 120];
        for (var i = 0; i < expected.Length; i++)
            Assert.InRange(gaps[i], expected[i] * 0.8, expected[i] * 1.4);
    }
}
