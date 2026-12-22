using System;
using System.Threading;

namespace ScreenRecorder.AudioSource
{
    /// <summary>
    /// Runs an action once, a little later, on a pool thread — the "try opening the device
    /// again" of a capture that failed. At most one run is pending: scheduling again replaces
    /// the one that was waiting, <see cref="Cancel"/> drops it. A device that keeps failing is
    /// therefore retried at the pace of the delay, never in a tight loop.
    /// </summary>
    internal sealed class DelayedRetry : IDisposable
    {
        private readonly object _lock = new object();
        private readonly Action _action;
        private readonly Timer _timer;
        private bool _pending;
        private bool _disposed;

        public DelayedRetry(Action action)
        {
            _action = action ?? throw new ArgumentNullException(nameof(action));
            _timer = new Timer(OnElapsed, null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>True while a run is waiting for its time.</summary>
        public bool IsPending
        {
            get { lock (_lock) return _pending; }
        }

        public void Schedule(int delayMilliseconds)
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                _pending = true;
                _timer.Change(Math.Max(0, delayMilliseconds), Timeout.Infinite);
            }
        }

        public void Cancel()
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                _pending = false;
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }

        private void OnElapsed(object state)
        {
            lock (_lock)
            {
                // Cancelled (or disposed) after the timer had already fired.
                if (!_pending || _disposed)
                    return;
                _pending = false;
            }

            // A timer callback has nobody to report to: an escaping exception ends the process.
            try { _action(); } catch { }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                _pending = false;
            }

            _timer.Dispose();
        }
    }
}
