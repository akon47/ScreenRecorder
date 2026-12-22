using System;
using System.Diagnostics;
using System.Threading;
using ScreenRecorder.Encoder;

namespace ScreenRecorder.VideoSource
{
    /// <summary>
    /// Pure grid arithmetic for the paced clock: where the ideal tick <c>k</c> sits on the QPC
    /// axis and how many grid steps a late wake-up has to advance. Targets are always computed
    /// from the origin (never by accumulating a truncated interval), so there is no long-run
    /// drift at rates whose period is not a whole number of QPC ticks.
    /// </summary>
    internal readonly struct FrameGrid
    {
        private readonly long _origin;
        private readonly long _fpsNumerator;
        private readonly long _fpsDenominator;
        private readonly long _frequency;

        public FrameGrid(long origin, int fpsNumerator, int fpsDenominator, long frequency)
        {
            if (fpsNumerator <= 0) throw new ArgumentOutOfRangeException(nameof(fpsNumerator));
            if (fpsDenominator <= 0) throw new ArgumentOutOfRangeException(nameof(fpsDenominator));

            _origin = origin;
            _fpsNumerator = fpsNumerator;
            _fpsDenominator = fpsDenominator;
            _frequency = frequency;
        }

        /// <summary>QPC tick of grid index <paramref name="index"/> (relative to the origin).</summary>
        public long TicksAt(long index)
        {
            long units = index * _fpsDenominator;
            long whole = units / _fpsNumerator;
            long rem = units % _fpsNumerator;
            // Rounded up, so IndexAt(TicksAt(k)) == k exactly.
            return _origin + whole * _frequency + (rem * _frequency + _fpsNumerator - 1) / _fpsNumerator;
        }

        /// <summary>
        /// Largest grid index whose tick is ≤ <paramref name="now"/> (0 before the origin).
        /// </summary>
        public long IndexAt(long now)
        {
            long elapsed = now - _origin;
            if (elapsed <= 0)
                return 0;

            long whole = elapsed / _frequency;
            long rem = elapsed % _frequency;
            return whole * _fpsNumerator / _fpsDenominator
                   + (whole * _fpsNumerator % _fpsDenominator * _frequency + rem * _fpsNumerator) / (_fpsDenominator * _frequency);
        }
    }

    /// <summary>
    /// QPC ideal-grid pacer. Calls <c>onTick(k, missed)</c> once per wake-up with the current
    /// grid index <c>k</c> (PTS = k in a 1/fps time base — the ideal grid, NOT the wake time)
    /// and the number of grid indices skipped since the previous tick because the thread woke
    /// late. What happens to the skipped indices (repeat for CFR, skip for VFR) is the
    /// source's policy, not the clock's. Pausing holds the grid index and shifts the pacing
    /// origin, so paused time is excluded from the recording.
    ///
    /// When and for how long the recording is paused is read from a <see cref="RecordingClock"/>
    /// — the recording's own, shared with the audio source, so both streams lose exactly the
    /// same time. (Each stream timing the pause by when its own thread noticed it would shift
    /// them against each other by a few milliseconds per pause, adding up.)
    /// </summary>
    internal sealed class PacedClock
    {
        private readonly int _fpsNumerator;
        private readonly int _fpsDenominator;
        private readonly long _t0;
        private readonly Action<long, int> _onTick;
        private readonly RecordingClock _pauseClock;
        private readonly bool _ownsPauseClock;
        private long _lateTicks;
        private long _currentIndex = -1;

        /// <param name="pauseClock">
        /// The recording's clock (already started at <paramref name="t0"/>), or null for a clock
        /// that is paused through <see cref="Pause"/> / <see cref="Resume"/> on its own.
        /// </param>
        public PacedClock(int fpsNumerator, int fpsDenominator, long t0, Action<long, int> onTick, RecordingClock pauseClock = null)
        {
            _fpsNumerator = fpsNumerator;
            _fpsDenominator = fpsDenominator;
            _t0 = t0;
            _onTick = onTick;

            _ownsPauseClock = pauseClock == null;
            _pauseClock = pauseClock ?? new RecordingClock();
            if (_ownsPauseClock)
                _pauseClock.Start(t0);
        }

        /// <summary>Grid indices skipped by late wake-ups (CFR fills them with repeats).</summary>
        public long LateTicks => Interlocked.Read(ref _lateTicks);

        /// <summary>The most recent grid index handed to onTick (-1 before the first tick).</summary>
        public long CurrentIndex => Interlocked.Read(ref _currentIndex);

        /// <summary>Pauses a clock that has no recording clock to follow (otherwise: pause that one).</summary>
        public void Pause()
        {
            if (_ownsPauseClock)
                _pauseClock.Pause();
        }

        public void Resume()
        {
            if (_ownsPauseClock)
                _pauseClock.Resume();
        }

        public void Run(CancellationToken ct)
        {
            using var waiter = new PrecisionWaiter();

            long k = 0;
            long previous = -1;

            while (!ct.IsCancellationRequested)
            {
                // pausedTotal: QPC ticks spent paused, excluded from the grid.
                if (_pauseClock.GetPauseState(out long pausedTotal))
                {
                    Thread.Sleep(10);
                    continue;
                }

                var grid = new FrameGrid(_t0 + pausedTotal, _fpsNumerator, _fpsDenominator, Stopwatch.Frequency);

                // Late: jump to the index the wall clock is actually at.
                long actual = grid.IndexAt(Stopwatch.GetTimestamp());
                if (actual > k)
                    k = actual;

                // Wait for the tick's grid time. A pause that began while waiting — or that
                // came and went meanwhile — moved the grid: look again instead of ticking.
                waiter.WaitUntil(grid.TicksAt(k), ct);
                if (ct.IsCancellationRequested)
                    break;
                if (_pauseClock.GetPauseState(out long pausedNow) || pausedNow != pausedTotal)
                    continue;

                int missed = previous < 0 ? 0 : (int)Math.Min(int.MaxValue, k - previous - 1);
                if (missed > 0)
                    Interlocked.Add(ref _lateTicks, missed);

                Interlocked.Exchange(ref _currentIndex, k);
                _onTick(k, missed);

                previous = k;
                k++;
            }
        }
    }
}
