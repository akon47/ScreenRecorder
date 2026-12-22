using System;

namespace ScreenRecorder.AudioSource
{
    /// <summary>
    /// Per-source ring buffer of 48k/2ch interleaved float samples, decoupling a capture's own
    /// callback cadence from the mixer's fixed-block pull. Single producer (capture thread) /
    /// single consumer (audio push thread). Read silence-fills on underrun — the normal idle case
    /// (e.g. loopback delivers nothing while no audio plays), so the output stream never stalls.
    ///
    /// With a cushion, reading starts only once a whole block plus the cushion is buffered, and
    /// starts over that way whenever the buffer ran dry. Sound that begins after silence (the
    /// start of a recording, a resume, the first sound a silent PC plays) then comes out whole,
    /// a few tens of ms later, instead of in pieces: packets arrive in bursts, and a reader that
    /// takes whatever is there cuts a hole into the sound every time a burst is late.
    /// </summary>
    internal sealed class SourceTimeline
    {
        private const int Channels = 2;

        private readonly object _lock = new object();
        private readonly float[] _ring; // interleaved, capacity in floats
        private readonly int _capacityFrames;
        private readonly int _cushionFrames;
        private bool _flowing;
        private int _waitedFrames;
        private int _writePos;  // float index
        private int _readPos;   // float index
        private int _availFrames;
        private long _overflowFrames;
        private long _underrunFrames;

        /// <param name="cushionFrames">
        /// Frames to have in hand beyond the block being read before reading starts (again);
        /// 0 = read whatever is there.
        /// </param>
        public SourceTimeline(int capacityFrames = 1024 * 16, int cushionFrames = 0)
        {
            if (capacityFrames < 1)
                throw new ArgumentOutOfRangeException(nameof(capacityFrames));
            if (cushionFrames < 0 || cushionFrames >= capacityFrames)
                throw new ArgumentOutOfRangeException(nameof(cushionFrames));

            _capacityFrames = capacityFrames;
            _cushionFrames = cushionFrames;
            _flowing = cushionFrames == 0;
            _ring = new float[capacityFrames * Channels];
        }

        public int CapacityFrames => _capacityFrames;

        /// <summary>
        /// False while the buffer is filling up to its cushion (reads return silence and take
        /// nothing). Always true without a cushion.
        /// </summary>
        public bool IsFlowing
        {
            get { lock (_lock) return _flowing; }
        }

        /// <summary>Frames currently buffered.</summary>
        public int AvailableFrames
        {
            get { lock (_lock) return _availFrames; }
        }

        /// <summary>Frames discarded because the consumer stalled (oldest dropped).</summary>
        public long OverflowFrames
        {
            get { lock (_lock) return _overflowFrames; }
        }

        /// <summary>Frames of silence substituted for missing data.</summary>
        public long UnderrunFrames
        {
            get { lock (_lock) return _underrunFrames; }
        }

        public void Write(ReadOnlySpan<float> interleaved, int frames)
        {
            if (frames <= 0)
                return;

            // More than the whole ring at once: only the newest part can survive.
            if (frames > _capacityFrames)
            {
                int skip = frames - _capacityFrames;
                interleaved = interleaved.Slice(skip * Channels);
                frames = _capacityFrames;
                lock (_lock)
                    _overflowFrames += skip;
            }

            int count = frames * Channels;
            lock (_lock)
            {
                // Drop oldest on overflow (severe stall only).
                if (_availFrames + frames > _capacityFrames)
                {
                    int overflow = _availFrames + frames - _capacityFrames;
                    _readPos = (_readPos + overflow * Channels) % _ring.Length;
                    _availFrames -= overflow;
                    _overflowFrames += overflow;
                }

                int first = Math.Min(count, _ring.Length - _writePos);
                interleaved.Slice(0, first).CopyTo(_ring.AsSpan(_writePos, first));
                if (first < count)
                    interleaved.Slice(first, count - first).CopyTo(_ring.AsSpan(0, count - first));

                _writePos = (_writePos + count) % _ring.Length;
                _availFrames += frames;
            }
        }

        /// <summary>Pops <paramref name="frames"/> frames into dst; silence-fills any shortfall.
        /// Returns the number of frames actually backed by real data.</summary>
        public int Read(Span<float> dst, int frames)
        {
            int count = frames * Channels;
            lock (_lock)
            {
                if (!_flowing && !TryStartFlowingLocked(frames))
                {
                    // Nothing is missing yet — the sound simply starts a moment later.
                    dst.Slice(0, count).Clear();
                    return 0;
                }

                int realFrames = Math.Min(frames, _availFrames);
                int realCount = realFrames * Channels;

                int first = Math.Min(realCount, _ring.Length - _readPos);
                _ring.AsSpan(_readPos, first).CopyTo(dst);
                if (first < realCount)
                    _ring.AsSpan(0, realCount - first).CopyTo(dst.Slice(first));

                _readPos = (_readPos + realCount) % _ring.Length;
                _availFrames -= realFrames;

                if (realCount < count)
                {
                    dst.Slice(realCount, count - realCount).Clear(); // silence-fill underrun
                    _underrunFrames += frames - realFrames;

                    // Ran dry: build the cushion again before the next sound.
                    if (_cushionFrames > 0)
                    {
                        _flowing = false;
                        _waitedFrames = 0;
                    }
                }

                return realFrames;
            }
        }

        /// <summary>
        /// Whether a read of <paramref name="frames"/> may take data now: the block and the
        /// cushion are there — or data sits in the buffer and no more came for as long as the
        /// cushion should have taken twice over (a sound shorter than the cushion, or a source
        /// that stopped): then what is there goes out rather than being held back for good.
        /// </summary>
        private bool TryStartFlowingLocked(int frames)
        {
            int needed = Math.Min(frames + _cushionFrames, _capacityFrames);
            if (_availFrames < needed)
            {
                if (_availFrames == 0)
                {
                    _waitedFrames = 0;
                    return false;
                }

                _waitedFrames += frames;
                if (_waitedFrames < 2 * needed)
                    return false;
            }

            _flowing = true;
            _waitedFrames = 0;
            return true;
        }

        /// <summary>Discards everything buffered (the source restarted).</summary>
        public void Clear()
        {
            lock (_lock)
            {
                _readPos = _writePos = 0;
                _availFrames = 0;
                _flowing = _cushionFrames == 0;
                _waitedFrames = 0;
            }
        }
    }
}
