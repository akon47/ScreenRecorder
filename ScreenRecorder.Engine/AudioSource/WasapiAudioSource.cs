using System;
using System.Diagnostics;
using System.Threading;
using FFmpeg.AutoGen;
using MediaEncoder;
using ScreenRecorder.Encoder;

namespace ScreenRecorder.AudioSource
{
    /// <summary>Which audio endpoints a recording captures.</summary>
    public sealed class AudioSourceOptions
    {
        /// <summary>Capture what the PC plays (WASAPI loopback of a render endpoint).</summary>
        public bool CaptureSystemAudio = true;

        /// <summary>Render endpoint id to loop back; null/empty = the default output device.</summary>
        public string SystemAudioDeviceId;

        /// <summary>Capture a microphone / line-in (WASAPI capture endpoint).</summary>
        public bool CaptureMicrophone;

        /// <summary>Capture endpoint id; null/empty = the default recording device.</summary>
        public string MicrophoneDeviceId;

        /// <summary>Where device trouble is noted, or null.</summary>
        public IEngineLog Log;

        public bool HasAnySource => CaptureSystemAudio || CaptureMicrophone;
    }

    /// <summary>
    /// The audio capture source: captures system loopback and/or a microphone, resamples each
    /// to 48k/2ch interleaved float, mixes them, and pushes fixed 1024-sample 48k/2ch/S16
    /// blocks into the recorder on a drift-free sample-clock cadence sharing the video's QPC t0.
    /// The push loop emits a block every tick unconditionally (silence-filled on capture
    /// underrun), so the encoded sample count is gap-free → A/V stays aligned regardless of
    /// capture jitter or device hot-swap. Each source's resampling ratio is servoed on its
    /// buffer fill, so the stream follows the device's own clock over long recordings without
    /// ever dropping or inserting samples.
    /// </summary>
    public sealed unsafe class WasapiAudioSource : IDisposable
    {
        private const int Block = 1024;
        private const int OutRate = 48000;
        private const int OutChannels = 2;

        /// <summary>Minimum buffer fill the servo maintains (20 ms): headroom for packet jitter.</summary>
        private const int TargetFillFrames = 960;

        /// <summary>Ticks without any captured data after which a source counts as idle (~0.5 s).</summary>
        private const int IdleTicks = 24;

        /// <summary>One captured endpoint: capture → resample (servoed) → timeline.</summary>
        private sealed class Channel : IDisposable
        {
            public readonly WasapiCaptureBase Capture;
            public readonly SourceTimeline Timeline = new SourceTimeline(cushionFrames: TargetFillFrames);
            public readonly AudioRateServo Servo = new AudioRateServo(OutRate, TargetFillFrames);
            private AudioResampler _resampler;
            private float[] _out = Array.Empty<float>();
            private float[] _stereo = Array.Empty<float>();
            private long _writtenFrames;
            private int _idleTicks;

            public Channel(WasapiCaptureBase capture)
            {
                Capture = capture;
                Capture.DataReady += OnData;
            }

            private void OnData(float[] interleaved, int frames, long qpcStart)
            {
                int rate = Capture.SampleRate;
                int channels = Capture.Channels;
                if (rate <= 0 || channels <= 0 || frames <= 0)
                    return;

                // Channel counts without a speaker layout (9, 18, 32: audio interfaces) cannot be
                // mixed down by the resampler.
                if (!AudioResampler.HasLayout(channels))
                {
                    if (_stereo.Length < frames * 2)
                        _stereo = new float[frames * 2];

                    FoldToStereo(interleaved, _stereo, frames, channels);
                    interleaved = _stereo;
                    channels = 2;
                }

                // The device (and with it the format) can change mid-recording.
                if (_resampler == null || _resampler.InRate != rate || _resampler.InChannels != channels)
                {
                    // Forget the old one first: should creating the new one fail, a disposed
                    // resampler must not be used for the next block.
                    AudioResampler old = _resampler;
                    _resampler = null;
                    old?.Dispose();
                    _resampler = new AudioResampler(
                        SampleFormat.FLT, rate, channels,
                        AVSampleFormat.AV_SAMPLE_FMT_FLT, OutRate, OutChannels,
                        enableRateCompensation: true);
                }

                _resampler.SetCompensation(Servo.CompensationPpm);

                int outFrames;
                fixed (float* pIn = interleaved)
                {
                    byte* inData = (byte*)pIn;
                    outFrames = _resampler.Resample(&inData, frames);
                }

                if (outFrames <= 0)
                    return;

                int outCount = outFrames * OutChannels;
                if (_out.Length < outCount)
                    _out = new float[outCount];

                new ReadOnlySpan<float>(_resampler.GetOutputPlane(0), outCount).CopyTo(_out);
                Timeline.Write(_out.AsSpan(0, outCount), outFrames);
                Interlocked.Add(ref _writtenFrames, outFrames);
            }

            /// <summary>Called once per mixer tick, after the tick's read.</summary>
            public void UpdateServo()
            {
                if (Interlocked.Exchange(ref _writtenFrames, 0) > 0)
                    _idleTicks = 0;
                else if (_idleTicks < int.MaxValue)
                    _idleTicks++;

                // Loopback delivers nothing while nothing plays: an empty buffer then is not a
                // clock error, so do not let the servo wind up against it. The same goes for a
                // buffer that is only filling up to its cushion.
                if (_idleTicks >= IdleTicks || !Timeline.IsFlowing)
                    Servo.Reset();
                else
                    Servo.Update(Timeline.AvailableFrames, Block);
            }

            public void Dispose()
            {
                Capture.DataReady -= OnData;
                Capture.Dispose();   // joins the capture thread → OnData cannot run afterwards
                _resampler?.Dispose();
                _resampler = null;
            }
        }

        /// <summary>Adds up the odd channels on the left and the even ones on the right: no input stays silent.</summary>
        internal static void FoldToStereo(float[] source, float[] target, int frames, int channels)
        {
            for (int f = 0; f < frames; f++)
            {
                float left = 0, right = 0;
                int offset = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    if ((c & 1) == 0)
                        left += source[offset + c];
                    else
                        right += source[offset + c];
                }

                target[f * 2] = left;
                target[f * 2 + 1] = right;
            }
        }

        private long _t0;
        private readonly IEngineLog _log;
        private readonly Recorder _recorder;
        private readonly Channel _loopback;
        private readonly Channel _mic;
        private readonly AudioMixer _mixer;

        private Thread _pushThread;
        private CancellationTokenSource _cts;
        private RecordingClock _pauseClock;
        private bool _ownsPauseClock;
        private long _pushedSamples;
        private bool _disposed;

        public bool IsLoopbackActive => _loopback != null && _loopback.Capture.IsActive;

        public bool IsMicrophoneActive => _mic != null && _mic.Capture.IsActive;

        /// <summary>Samples (per channel, 48 kHz) pushed to the recorder so far.</summary>
        public long PushedSamples => Interlocked.Read(ref _pushedSamples);

        /// <summary>Pauses a source that has no recording clock to follow (otherwise: pause that one).</summary>
        public void Pause()
        {
            if (_ownsPauseClock)
                _pauseClock?.Pause();
        }

        public void Resume()
        {
            if (_ownsPauseClock)
                _pauseClock?.Resume();
        }

        public WasapiAudioSource(AudioSourceOptions options, Recorder recorder)
        {
            if (options == null)
                throw new ArgumentNullException(nameof(options));

            _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));

            _log = options.Log;

            if (options.CaptureSystemAudio)
            {
                _loopback = new Channel(new LoopbackCapture(NullIfEmpty(options.SystemAudioDeviceId))
                    { Log = _log, LogName = "system sound" });
            }

            if (options.CaptureMicrophone)
            {
                _mic = new Channel(new MicrophoneCapture(NullIfEmpty(options.MicrophoneDeviceId))
                    { Log = _log, LogName = "microphone" });
            }

            _mixer = new AudioMixer(_loopback?.Timeline, _mic?.Timeline);
        }

        /// <summary>
        /// Legacy shape: system loopback always, microphone when <paramref name="micDeviceId"/>
        /// is non-null ("" = default microphone).
        /// </summary>
        public WasapiAudioSource(string loopbackDeviceId, string micDeviceId, Recorder recorder)
            : this(new AudioSourceOptions
            {
                CaptureSystemAudio = true,
                SystemAudioDeviceId = loopbackDeviceId,
                CaptureMicrophone = micDeviceId != null,
                MicrophoneDeviceId = micDeviceId,
            }, recorder)
        {
        }

        private static string NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

        /// <summary>
        /// Starts capturing. <paramref name="t0"/> is the recording origin (QPC ticks) shared
        /// with the video source: sample 0 sits exactly there. With
        /// <paramref name="recordingClock"/> (started at the same origin) the source pauses
        /// whenever that clock is paused — and for exactly as long as the video does; without
        /// it, <see cref="Pause"/> / <see cref="Resume"/>.
        /// </summary>
        public void Start(long t0, RecordingClock recordingClock = null)
        {
            if (_pushThread != null)
                return;

            _t0 = t0;
            _ownsPauseClock = recordingClock == null;
            _pauseClock = recordingClock ?? new RecordingClock();
            if (_ownsPauseClock)
                _pauseClock.Start(t0);

            _cts = new CancellationTokenSource();
            _pushThread = new Thread(PushLoop)
            {
                Name = "WasapiAudioPush",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
            };
            _pushThread.Start();

            // Only now: opening a device takes tens to hundreds of milliseconds each. Were the
            // sound taken only after both are open, the thread would hurry through the time
            // that passed - using up in an instant what the first device delivered meanwhile,
            // which leaves a hole right after the sound began.
            _loopback?.Capture.Start();
            _mic?.Capture.Start();
        }

        private readonly AudioPeakMeter _peakMeter = new AudioPeakMeter();

        /// <summary>
        /// The loudest level written to the recording since the previous call, 0..1
        /// (0 while paused or silent). For a level meter.
        /// </summary>
        public float ReadPeak() => _peakMeter.Read();

        private void PushLoop()
        {
            CancellationToken ct = _cts.Token;
            using var waiter = new PrecisionWaiter();

            long cumulative = 0;
            bool wasPaused = false;
            short[] s16 = new short[Block * OutChannels];

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    // Paused: hold the sample count (audio PTS = sample count, so paused time is
                    // excluded). The paused time comes from the recording's clock — the same
                    // figure the video grid shifts by — and moves the pacing reference forward,
                    // so no burst follows the resume.
                    if (_pauseClock.GetPauseState(out long pausedTotal))
                    {
                        wasPaused = true;
                        Thread.Sleep(10);
                        continue;
                    }

                    if (wasPaused)
                    {
                        wasPaused = false;

                        // What was captured during the pause must not leak into the recording.
                        _loopback?.Timeline.Clear();
                        _mic?.Timeline.Clear();
                    }

                    long target = _t0 + pausedTotal + AudioHelper.GetDurationFromSamples(cumulative + Block, OutRate);
                    waiter.WaitUntil(target, ct);
                    if (ct.IsCancellationRequested)
                        break;

                    // Paused while waiting (or paused and resumed): the block's time moved.
                    if (_pauseClock.GetPauseState(out long pausedNow) || pausedNow != pausedTotal)
                        continue;

                    long blockTs = _t0 + AudioHelper.GetDurationFromSamples(cumulative, OutRate);
                    _mixer.MixBlock(s16, Block);
                    _peakMeter.Add(s16);
                    _loopback?.UpdateServo();
                    _mic?.UpdateServo();

                    fixed (short* p = s16)
                        _recorder.PushAudioFrame(new RawAudioFrame((nint)p, Block, OutRate, OutChannels, SampleFormat.S16, blockTs));

                    cumulative += Block;
                    Interlocked.Exchange(ref _pushedSamples, cumulative);
                }
            }
            catch (Exception ex)
            {
                // The audio thread must never take the process down; the recording continues
                // without further audio.
                _log.Note("The audio thread failed; the rest of the recording has no sound", ex);
            }
        }

        /// <summary>
        /// One line on how the buffers fared — silence that stood in for missing data, and
        /// data thrown away because nobody took it — for the note written when a recording ends.
        /// </summary>
        public string DescribeBuffers()
        {
            static string One(string name, Channel channel)
                => channel == null
                    ? null
                    : $"{name} (active {channel.Capture.IsActive}, silence-filled {channel.Timeline.UnderrunFrames} frames, discarded {channel.Timeline.OverflowFrames})";

            string system = One("system sound", _loopback);
            string mic = One("microphone", _mic);
            return system != null && mic != null ? system + ", " + mic : system ?? mic ?? "no source";
        }

        public void Stop()
        {
            _cts?.Cancel();
            _pushThread?.Join(2000);
            _pushThread = null;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            Stop();
            _loopback?.Dispose();
            _mic?.Dispose();
            _cts?.Dispose();
        }
    }
}
