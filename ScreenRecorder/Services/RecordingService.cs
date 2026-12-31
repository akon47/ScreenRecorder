using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaEncoder;
using ScreenRecorder.DirectX;
using ScreenRecorder.Encoder;
using ScreenRecorder.Models;
using ScreenRecorder.Region;
using ScreenRecorder.Views;

namespace ScreenRecorder.Services
{
    /// <summary>Where the recorder is in its life cycle.</summary>
    public enum RecordingState
    {
        Idle,

        /// <summary>
        /// A target was picked and waits for the start (<see cref="AppSettings.RecordOnSelection"/>
        /// is off): Start records it, Stop lets it go. Nothing is being recorded yet.
        /// </summary>
        Armed,

        /// <summary>The pre-record countdown is running (Stop cancels it).</summary>
        Countdown,

        Recording,
        Paused,
    }

    /// <summary>
    /// The recording workflow, from "the user pressed record" to "the file is saved":
    /// resolves the capture target (asking the user to pick on screen when needed), holds a
    /// picked target until the user starts it when they asked for that, runs the countdown,
    /// starts and stops the engine, shows the recording-area border, keeps the
    /// recorder's own windows out of the picture, and ends the recording gracefully when it
    /// cannot continue (window closed, write failure, disk full). The UI binds to its state;
    /// it has no UI of its own beyond what <see cref="IDialogService"/> shows.
    /// All members are for the UI thread.
    /// </summary>
    public sealed partial class RecordingService : ObservableObject, IDisposable, Controls.IAudioLevelSource
    {
        private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan DiskCheckInterval = TimeSpan.FromSeconds(5);

        private readonly AppSettings _settings;
        private readonly IDialogService _dialogs;
        private readonly CaptureExclusionService _exclusion;
        private readonly ClickHighlightService _clickHighlight;
        private readonly ScreenEncoder _encoder;
        private readonly Dispatcher _dispatcher;
        private readonly DispatcherTimer _timer;

        private CancellationTokenSource _countdownCancellation;
        private RecordingFrameWindow _frameWindow;
        private ResolvedCaptureTarget _armedTarget;
        private string _currentFile;
        private DateTime _lastDiskCheck;
        private bool _resolvingTarget;
        private bool _stopIsExplained;
        private string _savedWhileExplained;
        private bool _disposed;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsIdle))]
        [NotifyPropertyChangedFor(nameof(IsUnused))]
        [NotifyPropertyChangedFor(nameof(IsArmed))]
        [NotifyPropertyChangedFor(nameof(IsRecording))]
        [NotifyPropertyChangedFor(nameof(IsPaused))]
        [NotifyPropertyChangedFor(nameof(IsCountdown))]
        [NotifyPropertyChangedFor(nameof(IsBusy))]
        [NotifyPropertyChangedFor(nameof(CanPrepare))]
        private RecordingState _state = RecordingState.Idle;

        /// <summary>What the current (or last) recording — or the target waiting to be started — produces.</summary>
        [ObservableProperty]
        private RecordingKind _currentKind = RecordingKind.Video;

        /// <summary>Seconds left in the countdown (0 when none is running).</summary>
        [ObservableProperty]
        private int _countdownSeconds;

        /// <summary>Recorded time in whole seconds (paused time excluded).</summary>
        [ObservableProperty]
        private long _elapsedSeconds;

        /// <summary>Bytes written to the current file.</summary>
        [ObservableProperty]
        private long _bytesWritten;

        /// <summary>Frames lost because the encoder could not keep up.</summary>
        [ObservableProperty]
        private long _droppedFrames;

        /// <summary>True while a recording with sound is running: there is a level to show.</summary>
        [ObservableProperty]
        private bool _hasAudioLevel;

        /// <summary>Full path of the most recently finished recording, or null.</summary>
        [ObservableProperty]
        private string _lastSavedFile;

        /// <summary>
        /// True once the hardware encoders have been probed (see <see cref="HardwareEncoders"/>);
        /// until then nothing is known about them.
        /// </summary>
        [ObservableProperty]
        private bool _isHardwareDetected;

        public bool IsIdle => State == RecordingState.Idle;

        /// <summary>
        /// Idle and nothing being picked either. The picker belongs to the idle state, but
        /// nothing may pop up over it, let alone close the app.
        /// </summary>
        public bool IsUnused => State == RecordingState.Idle && !_resolvingTarget;

        public bool IsArmed => State == RecordingState.Armed;
        public bool IsRecording => State == RecordingState.Recording;
        public bool IsPaused => State == RecordingState.Paused;
        public bool IsCountdown => State == RecordingState.Countdown;

        /// <summary>
        /// True while there is something for Stop to end: a waiting target, the countdown or
        /// the recording itself.
        /// </summary>
        public bool IsBusy => State != RecordingState.Idle;

        /// <summary>
        /// True while nothing is under way yet (idle, or a picked target that only waits):
        /// settings may change and a target may be picked.
        /// </summary>
        public bool CanPrepare => State == RecordingState.Idle || State == RecordingState.Armed;

        /// <summary>Raised after a recording ended and its file was closed (argument: the file path).</summary>
        public event EventHandler<string> RecordingSaved;

        /// <param name="log">Where the engine notes what a recording ran into, or null.</param>
        public RecordingService(AppSettings settings, IDialogService dialogs, CaptureExclusionService exclusion,
            ClickHighlightService clickHighlight = null, IEngineLog log = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _exclusion = exclusion ?? throw new ArgumentNullException(nameof(exclusion));
            _clickHighlight = clickHighlight;
            _dispatcher = Dispatcher.CurrentDispatcher;
            _encoder = new ScreenEncoder(log);

            _encoder.CaptureStarting += OnCaptureStarting;
            _encoder.Stopped += OnEncoderStopped;
            _encoder.Interrupted += OnInterrupted;

            _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TickInterval };
            _timer.Tick += OnTick;

            _settings.PropertyChanged += OnSettingsChanged;
        }

        private void OnSettingsChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // The switch stays usable while recording, so it has to do something then.
            if (e.PropertyName == nameof(AppSettings.ExcludeFromCapture)
                && (State == RecordingState.Recording || State == RecordingState.Paused))
            {
                _exclusion.SetActive(_settings.ExcludeFromCapture);
            }
        }

        /// <summary>
        /// Probes the hardware encoders in the background (opening an encoder can take a
        /// moment) and publishes the result.
        /// </summary>
        public async Task DetectHardwareEncodersAsync()
        {
            await Task.Run(() =>
            {
                try
                {
                    HardwareEncoders.Detect();
                }
                catch
                {
                    // FFmpeg missing or broken: recording will report that when it starts.
                }
            });

            IsHardwareDetected = true;
        }

        #region Start

        /// <summary>
        /// Starts a recording of <paramref name="target"/> (the configured target when null),
        /// or resumes a paused one. Does nothing while a countdown is already running.
        /// <see cref="StartGifAsync"/> does the same for an animated GIF of an area the user
        /// picks on screen.
        /// <para>
        /// A target the user picks is recorded at once, or — with
        /// <see cref="AppSettings.RecordOnSelection"/> off — only held
        /// (<see cref="RecordingState.Armed"/>): starting with no target then records it,
        /// picking again replaces it, <see cref="Stop"/> lets it go.
        /// </para>
        /// </summary>
        public Task StartAsync(CaptureTarget target = null)
        {
            if (target == null && State == RecordingState.Armed)
                return StartArmedAsync();

            return StartAsync(target, RecordingKind.Video);
        }

        /// <inheritdoc cref="StartAsync(CaptureTarget)"/>
        public Task StartGifAsync() => StartAsync(CaptureTarget.UserSelection, RecordingKind.Gif);

        /// <summary>
        /// What the global shortcut of an on-screen recording does — one set of keys for the
        /// whole round: pick, start (when the pick only waits), stop. A waiting pick of the
        /// other kind is replaced by a new one of this kind.
        /// </summary>
        public Task ToggleSelectionAsync(RecordingKind kind)
        {
            if (State == RecordingState.Armed && CurrentKind == kind)
                return StartArmedAsync();

            if (!CanPrepare)
            {
                Stop();
                return Task.CompletedTask;
            }

            return StartAsync(CaptureTarget.UserSelection, kind);
        }

        /// <summary>
        /// Starts recording one window, chosen by name from the window list rather than on
        /// screen — which also works for a window that is completely covered by others.
        /// </summary>
        public Task StartWindowAsync(IntPtr windowHandle)
            => StartAsync(() => ResolveWindow(windowHandle), RecordingKind.Video, audioOnly: false, picked: true);

        private Task StartAsync(CaptureTarget target, RecordingKind kind)
        {
            target ??= _settings.CaptureTarget;
            return StartAsync(() => ResolveTarget(target), kind, target.Kind == CaptureTargetKind.AudioOnly,
                picked: target.Kind == CaptureTargetKind.UserSelection);
        }

        /// <param name="picked">The user chooses the target now, as opposed to it being the configured one.</param>
        private async Task StartAsync(Func<ResolvedCaptureTarget> resolveTarget, RecordingKind kind, bool audioOnly, bool picked)
        {
            // Picking on screen runs a nested message loop, so a shortcut can arrive in the
            // middle of it: that must neither open a second picker nor start something else.
            if (_resolvingTarget)
                return;

            switch (State)
            {
                case RecordingState.Paused:
                    Resume();
                    return;
                case RecordingState.Armed:
                    // Picking again replaces the target that was waiting.
                    Disarm();
                    break;
                case RecordingState.Idle:
                    break;
                default:
                    return;
            }

            if (!TryPrepare(kind, audioOnly, out ContainerFormat container))
                return;

            ResolvedCaptureTarget resolved;
            SetResolvingTarget(true);
            try
            {
                resolved = resolveTarget();
            }
            finally
            {
                SetResolvingTarget(false);
            }

            if (resolved == null)
                return;

            if (picked && !_settings.RecordOnSelection)
            {
                Arm(resolved, kind);
                return;
            }

            await BeginAsync(resolved, kind, container);
        }

        private void SetResolvingTarget(bool resolving)
        {
            _resolvingTarget = resolving;
            OnPropertyChanged(nameof(IsUnused));
        }

        /// <summary>Starts recording the target that was waiting.</summary>
        private Task StartArmedAsync()
        {
            // Settings can be changed while a target waits, so they are read only now. When
            // they do not allow a recording the target keeps waiting: fix them and start again.
            if (!TryPrepare(CurrentKind, audioOnly: false, out ContainerFormat container))
                return Task.CompletedTask;

            ResolvedCaptureTarget target = _armedTarget;
            if (target.WindowHandle != IntPtr.Zero)
            {
                // The window may have been moved since it was picked, or be gone.
                target = FindWindow(target.WindowHandle, out string error);
                if (target == null)
                {
                    // First let go, then tell: while the message is up a shortcut can already
                    // start the next recording, which this must not touch any more.
                    Disarm();
                    _dialogs.ShowError(error);
                    return Task.CompletedTask;
                }

                _armedTarget = target;
            }

            return BeginAsync(target, CurrentKind, container);
        }

        /// <summary>Countdown, then the engine. Entered idle, or armed with the target's border on screen.</summary>
        private async Task BeginAsync(ResolvedCaptureTarget target, RecordingKind kind, ContainerFormat container)
        {
            // A cancelled countdown goes back to where it started: a waiting target keeps waiting.
            if (!await RunCountdownAsync(_settings.RecordDelay, State))
                return;

            string error = null;
            if (target.WindowHandle != IntPtr.Zero)
            {
                // Closed, hidden or minimized while it was picked or counted down: what is on
                // the screen in its place now must not be recorded.
                target = FindWindow(target.WindowHandle, out error);
            }

            string filePath = RecordingRequestBuilder.BuildFilePath(_settings.RecordDirectory, DateTime.Now, container.Extension);
            ResolvedCaptureTarget wanted = target;
            if (target == null || File.Exists(filePath) || (error = StartEncoder(ref target, container, filePath)) != null)
            {
                Disarm();
                _exclusion.SetActive(false); // switched on just before the start that failed
                if (error != null)
                    _dialogs.ShowError(error);
                return;
            }

            // Recorded as a part of the screen: a border that follows the window would lie.
            if (target.WindowHandle != wanted.WindowHandle)
                CloseRecordingFrame();

            _armedTarget = null;
            _currentFile = filePath;
            CurrentKind = kind;
            ElapsedSeconds = 0;
            BytesWritten = 0;
            DroppedFrames = 0;
            _lastDiskCheck = DateTime.UtcNow;
            State = RecordingState.Recording;
            HasAudioLevel = _encoder.HasAudio;
            _timer.Start();

            ShowRecordingFrame(target);

            if (_settings.HighlightClicks && !target.AudioOnly)
                _clickHighlight?.Start();
        }

        /// <summary>Holds a picked target until the user starts it, outlined on screen.</summary>
        private void Arm(ResolvedCaptureTarget target, RecordingKind kind)
        {
            _armedTarget = target;
            CurrentKind = kind;
            ShowWaitingFrame(target);
            State = RecordingState.Armed;
        }

        /// <summary>Lets a waiting target go (does nothing when there is none).</summary>
        private void Disarm()
        {
            _armedTarget = null;
            CloseRecordingFrame();
            if (State == RecordingState.Armed)
                State = RecordingState.Idle;
        }

        /// <summary>
        /// Checks what can be checked before a recording is started — the folder, and that the
        /// settings give a file format — telling the user what is wrong.
        /// </summary>
        private bool TryPrepare(RecordingKind kind, bool audioOnly, out ContainerFormat container)
        {
            container = null;
            if (!CheckRecordDirectory())
                return false;

            container = RecordingRequestBuilder.ResolveContainer(_settings, kind, audioOnly);
            if (container == null)
            {
                if (audioOnly)
                    _dialogs.ShowError(Properties.Resources.AudioOnlyNeedsSource);
                return false;
            }

            if (audioOnly && !(_settings.RecordSystemAudio || _settings.RecordMicrophone))
            {
                _dialogs.ShowError(Properties.Resources.AudioOnlyNeedsSource);
                return false;
            }

            return true;
        }

        private bool CheckRecordDirectory()
        {
            if (Directory.Exists(_settings.RecordDirectory))
                return true;

            _dialogs.ShowError(string.IsNullOrWhiteSpace(_settings.RecordDirectory)
                ? Properties.Resources.TheRecordingPathIsNotSet
                : Properties.Resources.RecordingPathDoesNotExist);
            return false;
        }

        /// <summary>
        /// Turns the chosen target into concrete capture coordinates, letting the user pick on
        /// screen for <see cref="CaptureTargetKind.UserSelection"/>. Null = cancelled / invalid.
        /// </summary>
        private ResolvedCaptureTarget ResolveTarget(CaptureTarget target)
        {
            switch (target.Kind)
            {
                case CaptureTargetKind.AudioOnly:
                    return ResolvedCaptureTarget.ForAudioOnly();

                case CaptureTargetKind.PrimaryDisplay:
                    return ResolvedCaptureTarget.ForDisplay(System.Windows.Forms.Screen.PrimaryScreen.DeviceName);

                case CaptureTargetKind.Display:
                    if (MonitorInfo.GetMonitorInfo(target.DeviceName) == null)
                    {
                        _dialogs.ShowError(Properties.Resources.DisplayNotFound);
                        return null;
                    }

                    return ResolvedCaptureTarget.ForDisplay(target.DeviceName);

                case CaptureTargetKind.AllDisplays:
                    Rect desktop = Rect.Empty;
                    foreach (MonitorInfo monitor in MonitorInfo.GetActiveMonitorInfos())
                        desktop.Union(monitor.Bounds);
                    return desktop.IsEmpty ? null : ResolvedCaptureTarget.ForDesktopRegion(desktop, showFrame: false);

                case CaptureTargetKind.UserSelection:
                    return ResolveUserSelection();

                default:
                    return null;
            }
        }

        /// <summary>A window picked from the list, telling the user when it cannot be recorded.</summary>
        private ResolvedCaptureTarget ResolveWindow(IntPtr windowHandle)
        {
            ResolvedCaptureTarget target = FindWindow(windowHandle, out string error);
            if (target == null)
                _dialogs.ShowError(error);
            return target;
        }

        /// <summary>Where a window is now, and on which monitor; null (and why) when it cannot be recorded.</summary>
        private static ResolvedCaptureTarget FindWindow(IntPtr windowHandle, out string error)
        {
            error = null;
            Rect? bounds = WindowRegion.GetVirtualBounds(windowHandle);
            MonitorInfo monitor = bounds == null ? null : MonitorOf(bounds.Value);
            if (monitor == null)
            {
                // Closed, hidden or minimized in the meantime.
                error = Properties.Resources.WindowNotAvailable;
                return null;
            }

            // The monitor-relative rectangle is what gets recorded should the window refuse
            // to be captured as itself.
            Rect onMonitor = Rect.Intersect(bounds.Value, monitor.Bounds);
            Rect? region = RecordingRequestBuilder.NormalizeRegion(Rect.Offset(onMonitor, -monitor.Bounds.X, -monitor.Bounds.Y));
            if (region == null)
            {
                error = Properties.Resources.RegionSizeError;
                return null;
            }

            return ResolvedCaptureTarget.ForWindow(windowHandle, monitor.DeviceName, region.Value, bounds.Value);
        }

        /// <summary>The monitor a rectangle is on: the one holding its center, else the first it touches.</summary>
        private static MonitorInfo MonitorOf(Rect bounds)
        {
            MonitorInfo[] monitors = MonitorInfo.GetActiveMonitorInfos();
            var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            return monitors.FirstOrDefault(m => m.Bounds.Contains(center))
                ?? monitors.FirstOrDefault(m => m.Bounds.IntersectsWith(bounds));
        }

        private ResolvedCaptureTarget ResolveUserSelection()
        {
            RegionSelectionResult selection = _dialogs.SelectRegion(_settings.RegionSelectionMode, out RegionSelectionMode lastMode);
            _settings.RegionSelectionMode = lastMode;
            if (selection == null)
                return null;

            if (selection.Mode == RegionSelectionMode.DisplayRegion)
                return ResolvedCaptureTarget.ForDisplay(selection.DeviceName);

            // An area dragged across monitors has no single monitor: it is recorded as a
            // rectangle of the desktop.
            if (selection.DeviceName == null)
            {
                Rect? spanning = RecordingRequestBuilder.NormalizeRegion(selection.DesktopRegion);
                if (spanning == null)
                {
                    _dialogs.ShowError(Properties.Resources.RegionSizeError);
                    return null;
                }

                return ResolvedCaptureTarget.ForDesktopRegion(spanning.Value, showFrame: true);
            }

            Rect? region = RecordingRequestBuilder.NormalizeRegion(selection.Region);
            if (region == null)
            {
                _dialogs.ShowError(Properties.Resources.RegionSizeError);
                return null;
            }

            Rect desktopRegion = new Rect(selection.DesktopRegion.X, selection.DesktopRegion.Y, region.Value.Width, region.Value.Height);

            return selection.WindowHandle != IntPtr.Zero
                ? ResolvedCaptureTarget.ForWindow(selection.WindowHandle, selection.DeviceName, region.Value, desktopRegion)
                : ResolvedCaptureTarget.ForRegion(selection.DeviceName, region.Value, desktopRegion);
        }

        /// <summary>
        /// Counts down, then returns to <paramref name="origin"/> (the state it was started
        /// in); false when it was cancelled (Stop) or the app is going away.
        /// </summary>
        private async Task<bool> RunCountdownAsync(int seconds, RecordingState origin)
        {
            if (seconds <= 0)
                return true;

            _countdownCancellation = new CancellationTokenSource();
            State = RecordingState.Countdown;
            try
            {
                for (int remaining = seconds; remaining > 0; remaining--)
                {
                    CountdownSeconds = remaining;
                    await Task.Delay(1000, _countdownCancellation.Token);
                }

                // Stopped after the last second had passed, but before this got its turn.
                return !_disposed && !_countdownCancellation.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                CountdownSeconds = 0;
                _countdownCancellation.Dispose();
                _countdownCancellation = null;
                if (State == RecordingState.Countdown)
                    State = _disposed ? RecordingState.Idle : origin;
            }
        }

        /// <summary>
        /// Starts the engine; returns what to tell the user when that failed, else null.
        /// <paramref name="target"/> becomes what is really recorded.
        /// </summary>
        private string StartEncoder(ref ResolvedCaptureTarget target, ContainerFormat container, string filePath)
        {
            // Asked only when it matters: the answer may take a probe of the encoders.
            bool av1Usable = _settings.VideoCodec != VideoCodec.Av1
                || HardwareEncoders.GetBest(VideoCodec.Av1, RecordingRequestBuilder.EffectiveRateControl(_settings)) != HwAccel.Software;

            try
            {
                _encoder.Start(RecordingRequestBuilder.Build(_settings, target, container, filePath, av1Usable));
                return null;
            }
            catch when (target.WindowHandle != IntPtr.Zero)
            {
                TryDelete(filePath);

                // Some windows cannot be captured as a window; record that part of the screen
                // instead - but only while the window is there to be seen.
                ResolvedCaptureTarget now = FindWindow(target.WindowHandle, out string error);
                if (now == null)
                    return error;

                target = now.AsRegion();
                return StartEncoder(ref target, container, filePath);
            }
            catch
            {
                TryDelete(filePath);
                return Properties.Resources.FailedToStartRecording;
            }
        }

        private static void TryDelete(string filePath)
        {
            try
            {
                if (File.Exists(filePath) && new FileInfo(filePath).Length == 0)
                    File.Delete(filePath);
            }
            catch
            {
            }
        }

        #endregion

        /// <summary>The loudest level recorded since the previous call (0..1) — for the level meter.</summary>
        public float ReadAudioPeak() => _encoder.ReadAudioPeak();

        #region Pause / resume / stop

        public void Pause()
        {
            if (State != RecordingState.Recording)
                return;

            _encoder.Pause();
            State = RecordingState.Paused;
        }

        public void Resume()
        {
            if (State != RecordingState.Paused)
                return;

            _encoder.Resume();
            State = RecordingState.Recording;
        }

        /// <summary>
        /// Stops the recording (the file is finalized before this returns), cancels the
        /// countdown, or lets a waiting target go.
        /// </summary>
        public void Stop()
        {
            if (_countdownCancellation != null)
            {
                _countdownCancellation.Cancel();
                return;
            }

            if (State == RecordingState.Armed)
            {
                Disarm();
                return;
            }

            if (State == RecordingState.Recording || State == RecordingState.Paused)
                _encoder.Stop(); // → OnEncoderStopped
        }

        #endregion

        #region Engine events

        private void OnCaptureStarting(object sender, EventArgs e)
        {
            // Raised inside Start, before the first frame is captured.
            _exclusion.SetActive(_settings.ExcludeFromCapture);
        }

        private void OnEncoderStopped(object sender, RecordingStoppedEventArgs e)
        {
            _timer.Stop();
            _clickHighlight?.Stop();
            CloseRecordingFrame();
            _exclusion.SetActive(false);

            string file = _currentFile;
            _currentFile = null;
            HasAudioLevel = false;
            State = RecordingState.Idle;

            FinishRecording(file, e.Completed);
        }

        /// <summary>Tells how the recording ended: saved, or left without a proper end (disk full, share gone).</summary>
        internal void FinishRecording(string file, bool completed)
        {
            if (file == null || !File.Exists(file))
                return;

            LastSavedFile = file;
            if (completed && _stopIsExplained)
            {
                // A notification cannot be clicked while the message is up: it comes after it.
                _savedWhileExplained = file;
            }
            else if (completed)
            {
                RecordingSaved?.Invoke(this, file);
            }
            else if (!_stopIsExplained && !_disposed)
            {
                // Not from inside Stop: the message waits for the user.
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_disposed)
                        _dialogs.ShowError(Properties.Resources.RecordingNotFinalized);
                }));
            }
        }

        private void OnInterrupted(object sender, RecordingInterruptedEventArgs e)
        {
            // Raised on a pool thread: finish on the UI thread.
            _dispatcher.BeginInvoke(new Action(() => StopWithMessage(MessageFor(e.Reason))));
        }

        private static string MessageFor(RecordingInterruption reason)
        {
            switch (reason)
            {
                case RecordingInterruption.TargetClosed: return Properties.Resources.RecordingStoppedTargetClosed;
                case RecordingInterruption.WriteFailed: return Properties.Resources.RecordingStoppedWriteFailed;
                default: return Properties.Resources.RecordingStoppedCaptureFailed;
            }
        }

        private void StopWithMessage(string message)
        {
            if (State != RecordingState.Recording && State != RecordingState.Paused)
                return;

            _savedWhileExplained = null;
            _stopIsExplained = true;
            try
            {
                Stop();
            }
            finally
            {
                _stopIsExplained = false;
            }

            string saved = _savedWhileExplained;
            _savedWhileExplained = null;
            _dialogs.ShowError(message);
            if (saved != null && !_disposed)
                RecordingSaved?.Invoke(this, saved);
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (!_encoder.IsRunning)
                return;

            RecordingStatistics stats = _encoder.GetStatistics();
            ElapsedSeconds = (long)stats.Elapsed.TotalSeconds; // notifies only when the second changes
            BytesWritten = stats.BytesWritten;
            DroppedFrames = stats.DroppedFrames;

            if (DateTime.UtcNow - _lastDiskCheck >= DiskCheckInterval)
            {
                _lastDiskCheck = DateTime.UtcNow;
                if (IsDiskAlmostFull(_currentFile))
                    StopWithMessage(Properties.Resources.RecordingStoppedLowDiskSpace);
            }
        }

        /// <summary>
        /// True when the drive holding <paramref name="filePath"/> is nearly out of space.
        /// Stopping early leaves a finalized file instead of a failed write.
        /// </summary>
        internal static bool IsDiskAlmostFull(string filePath)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(filePath));
                if (string.IsNullOrEmpty(root))
                    return false;

                return new DriveInfo(root).AvailableFreeSpace < RecordingRequestBuilder.MinimumFreeDiskBytes;
            }
            catch
            {
                return false; // network paths etc.: let the write itself decide
            }
        }

        #endregion

        #region Recording-area border

        private void ShowRecordingFrame(ResolvedCaptureTarget target)
        {
            if (!_settings.ShowRecordingFrame || target.AudioOnly || target.FrameRegion.IsEmpty)
            {
                CloseRecordingFrame(); // the border of a target that was waiting
                return;
            }

            if (_frameWindow != null)
            {
                // The target was waiting: its border is already in place.
                _frameWindow.IsRecording = true;
                return;
            }

            // The encoder falls back to region capture when a window cannot be captured as
            // itself; only follow the window when it really is being captured.
            IntPtr follow = target.WindowHandle;
            _frameWindow = new RecordingFrameWindow(target.FrameRegion, follow);
            _frameWindow.Show();
        }

        /// <summary>
        /// The border of a target that waits for the start. Shown whatever the border setting
        /// says: it is the only thing on screen that tells where the recording is going to be.
        /// </summary>
        private void ShowWaitingFrame(ResolvedCaptureTarget target)
        {
            Rect region = target.FrameRegion;
            if (region.IsEmpty)
            {
                // A whole display has no border while it is recorded, but has to be marked now.
                MonitorInfo monitor = MonitorInfo.GetMonitorInfo(target.DeviceName);
                if (monitor == null)
                    return;
                region = RecordingFrameWindow.InsideOf(monitor.Bounds);
            }

            _frameWindow = new RecordingFrameWindow(region, target.WindowHandle, isRecording: false);
            _frameWindow.Show();
        }

        private void CloseRecordingFrame()
        {
            try
            {
                _frameWindow?.Close();
            }
            catch
            {
            }

            _frameWindow = null;
        }

        #endregion

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _settings.PropertyChanged -= OnSettingsChanged;
            _countdownCancellation?.Cancel();
            _timer.Stop();

            _encoder.Interrupted -= OnInterrupted;
            _encoder.Dispose(); // stops and finalizes a running recording
            _encoder.CaptureStarting -= OnCaptureStarting;
            _encoder.Stopped -= OnEncoderStopped;

            CloseRecordingFrame();
            _clickHighlight?.Stop();
        }
    }
}
