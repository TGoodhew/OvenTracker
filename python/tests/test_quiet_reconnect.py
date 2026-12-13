"""Reconnecting when the meter goes quiet (#67), as the C# app's QuietReconnectTests: soon after it stops, then
less and less often while it stays quiet, as a stalled link and a meter that's switched off look the same."""
from __future__ import annotations

import time
from datetime import datetime, timezone

import conftest  # noqa: F401  (puts python/src on the path)
from oventracker.meter.base import MeterReading, ReadingStatus, TemperatureMeter
from oventracker.session.meter_poller import MeterPoller, quiet_wait


def _ok() -> MeterReading:
    return MeterReading(datetime.now(timezone.utc), ReadingStatus.Ok, 20.0, "20.0")


class StallingMeter(TemperatureMeter):
    """A link that stalls after a few readings: reads time out until it's connected again."""

    def __init__(self, good_reads: int) -> None:
        self.good_reads = good_reads
        self.reads = 0
        self.stalled = False
        self.timed_out = 0
        self.connects = 0

    @property
    def location(self) -> str:
        return "stalling"

    def connect(self):  # type: ignore[override]
        self.connects += 1
        self.stalled = False
        return None

    def disconnect(self) -> None:
        pass

    def read(self):  # type: ignore[override]
        self.reads += 1
        if self.reads == self.good_reads + 1:
            self.stalled = True
        if self.stalled:
            self.timed_out += 1
            raise TimeoutError("No reply.")
        return _ok()


class SwitchedOffMeter(TemperatureMeter):
    """A meter that switches itself off after a few readings, so connecting fails too, until it's woken."""

    def __init__(self, good_reads: int, wake_on_connect: int) -> None:
        self.good_reads = good_reads
        self.wake_on_connect = wake_on_connect
        self.reads = 0
        self.off = False
        self.connects_at: list[float] = []
        self._t0 = time.perf_counter()

    @property
    def location(self) -> str:
        return "off"

    def connect(self):  # type: ignore[override]
        self.connects_at.append(time.perf_counter() - self._t0)
        if len(self.connects_at) >= self.wake_on_connect:
            self.off = False
        if self.off:
            raise TimeoutError("The meter didn't answer.")
        return None

    def disconnect(self) -> None:
        pass

    def read(self):  # type: ignore[override]
        self.reads += 1
        if self.reads == self.good_reads + 1:
            self.off = True
        if self.off:
            raise TimeoutError("No reply.")
        return _ok()


def _run_until(poller: MeterPoller, enough: int, limit: float) -> int:
    poller.start()
    deadline = time.monotonic() + limit
    readings = 0
    try:
        while time.monotonic() < deadline and readings < enough:
            readings += sum(1 for _ in poller.readings.drain())
            time.sleep(0.005)
    finally:
        poller.stop()
    return readings


def test_the_waits_grow_then_stay_at_two_minutes():
    waits = MeterPoller(StallingMeter(1), 1).quiet_reconnect_waits
    assert [quiet_wait(waits, n) for n in (0, 1, 2, 3, 50)] == [15, 30, 60, 120, 120]


def test_a_stalled_link_is_reconnected_after_fifteen_seconds():
    meter = StallingMeter(good_reads=5)
    poller = MeterPoller(meter, 1, speed=600, connected=True)
    readings = _run_until(poller, 20, 20)
    assert readings >= 20
    assert poller.reconnects == 1
    assert meter.connects == 1
    assert 14 <= meter.timed_out <= 16  # about 15 s of readings lost, not 2 min
    assert poller.quiet_reconnects == 0  # the count starts again once readings come back


def test_a_meter_thats_off_is_tried_less_and_less_often_and_carries_on_when_woken():
    # At 120× real time. It's woken by the fifth connect, after about 15 + 2 + 30 + 60 + 120 + 120 s.
    speed = 120
    meter = SwitchedOffMeter(good_reads=3, wake_on_connect=5)
    poller = MeterPoller(meter, 1, speed=speed, connected=True)
    readings = _run_until(poller, 10, 20)
    assert readings >= 10
    assert len(meter.connects_at) == 5
    assert poller.reconnects == 1
    # In the meter's time, the waits between failed attempts: 30 s, 1 min, 2 min, 2 min.
    gaps = [(b - a) * speed for a, b in zip(meter.connects_at, meter.connects_at[1:])]
    for gap, expected in zip(gaps, [30, 60, 120, 120]):
        assert expected * 0.8 <= gap <= expected * 1.4, gaps
