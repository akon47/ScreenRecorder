using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenRecorder.Encoder;
using ScreenRecorder.ViewModels;

namespace ScreenRecorder.Services
{
    /// <summary>
    /// Decides when to look for a new version and how the user gets to know about one — as
    /// quietly as a tool that is mostly a 240×72 toolbar should:
    /// <list type="bullet">
    /// <item>A new version is <b>announced once</b>, by a notification in the corner of the
    /// screen (the one a saved recording uses). Never while something is being recorded or
    /// picked: it waits until the recorder has been idle for a moment.</item>
    /// <item>After that it only <b>shows where one looks</b>: a dot on the settings button, a
    /// line at the bottom of the settings flyout, and the menu's "Check for updates…" reading
    /// "Update to x.y.z".</item>
    /// <item>Nothing is downloaded, let alone installed, before the user says so (the update
    /// window, <see cref="UpdateViewModel"/>).</item>
    /// </list>
    /// Checks run a few seconds after start-up and then every few hours; a failed one is
    /// simply tried again later, at growing intervals. For the UI thread.
    /// </summary>
    public sealed partial class UpdateCoordinator : ObservableObject, IDisposable
    {
        public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

        /// <summary>The recorder must have been idle this long before a new version is announced.</summary>
        public static readonly TimeSpan AnnounceDelay = TimeSpan.FromSeconds(8);

        /// <summary>Waits after the 1st, 2nd, 3rd... failed check in a row (the last one repeats).</summary>
        internal static readonly TimeSpan[] RetryDelays =
        {
            TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30),
        };

        private readonly IUpdateService _service;
        private readonly AppSettings _settings;
        private readonly IDialogService _dialogs;
        private readonly Func<bool> _isRecorderIdle;
        private readonly INotifyPropertyChanged _recorder;
        private readonly IEngineLog _log;
        private readonly bool _isPortable;

        private DispatcherTimer _checkTimer;
        private DispatcherTimer _announceTimer;
        private int _failuresInARow;
        private bool _checking;
        private bool _disposed;

        /// <summary>The newer version that was found, or null.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsUpdateAvailable))]
        [NotifyPropertyChangedFor(nameof(MenuText))]
        [NotifyPropertyChangedFor(nameof(BannerText))]
        private UpdateManifest _available;

        /// <summary>False in a build that cannot verify updates: there is nothing to show at all.</summary>
        public bool IsSupported => _service.IsSupported;

        public bool IsUpdateAvailable => Available != null;

        /// <summary>The menu item: "Check for updates…", or "Update to 3.3.0" once one is known.</summary>
        public string MenuText => Available == null
            ? Properties.Resources.UpdateCheckMenu
            : Format(Properties.Resources.UpdateToVersionFormat, Available);

        /// <summary>The line in the settings flyout ("Version 3.3.0 is available"), or null.</summary>
        public string BannerText => Available == null ? null : Format(Properties.Resources.UpdateAvailableFormat, Available);

        /// <summary>The installer is running: the app has to close now.</summary>
        public event EventHandler InstallerStarted;

        /// <param name="isRecorderIdle">True while nothing is being recorded, picked or counted down.</param>
        /// <param name="recorder">Raises PropertyChanged when that may have changed, or null.</param>
        public UpdateCoordinator(IUpdateService service, AppSettings settings, IDialogService dialogs,
            Func<bool> isRecorderIdle, INotifyPropertyChanged recorder = null, IEngineLog log = null, bool isPortable = false)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _isRecorderIdle = isRecorderIdle ?? (() => true);
            _recorder = recorder;
            _log = log;
            _isPortable = isPortable;

            if (_recorder != null)
                _recorder.PropertyChanged += OnRecorderChanged;
            _settings.PropertyChanged += OnSettingsChanged;
        }

        /// <summary>
        /// Begins the periodic checks, and tells the user when the app has just been updated.
        /// </summary>
        public void Start()
        {
            AnnounceUpdated();

            if (!IsSupported || _checkTimer != null)
                return;

            _announceTimer = new DispatcherTimer { Interval = AnnounceDelay };
            _announceTimer.Tick += (s, e) =>
            {
                _announceTimer.Stop();
                AnnounceIfDue();
            };

            _checkTimer = new DispatcherTimer { Interval = FirstCheckDelay };
            _checkTimer.Tick += async (s, e) =>
            {
                _checkTimer.Stop();
                TimeSpan next = await CheckQuietlyAsync();
                if (!_disposed)
                {
                    _checkTimer.Interval = next;
                    _checkTimer.Start();
                }
            };
            _checkTimer.Start();
        }

        /// <summary>
        /// One line when a newer version than last time is running — whichever way it got
        /// there (the update window, winget, a downloaded installer).
        /// </summary>
        internal void AnnounceUpdated()
        {
            string current = _service.CurrentVersion.ToString(3);
            bool updated = Version.TryParse(_settings.LastRunVersion, out Version last) && last < _service.CurrentVersion;
            _settings.LastRunVersion = current;

            if (updated)
            {
                _log.Note($"Updated from {last.ToString(3)} to {current}");
                _dialogs.ShowUpdatedNotification(current);
            }
        }

        /// <summary>
        /// One background check (unless switched off in the settings). Returns how long to
        /// wait before the next one.
        /// </summary>
        public async Task<TimeSpan> CheckQuietlyAsync()
        {
            if (!IsSupported || !_settings.CheckForUpdates || _checking)
                return CheckInterval;

            _checking = true;
            try
            {
                UpdateManifest found = await _service.CheckAsync(CancellationToken.None);
                if (_failuresInARow > 0)
                    _log.Note("Update check works again");
                _failuresInARow = 0;

                OnChecked(found, seenByUser: false);
                return CheckInterval;
            }
            catch (Exception ex)
            {
                // Offline, a release half uploaded...: say so once, then just keep trying.
                if (_failuresInARow == 0)
                    _log.Note("Update check failed; trying again later", ex);

                TimeSpan wait = RetryDelays[Math.Min(_failuresInARow, RetryDelays.Length - 1)];
                _failuresInARow++;
                return wait;
            }
            finally
            {
                _checking = false;
            }
        }

        /// <param name="seenByUser">The user is looking at the result (the update window): no need to announce it.</param>
        private void OnChecked(UpdateManifest found, bool seenByUser)
        {
            if (found != null && (Available == null || Available.Version != found.Version))
                _log.Note($"Version {found.Version.ToString(3)} is available (running {_service.CurrentVersion.ToString(3)})");

            Available = found;

            if (found == null)
                return;

            if (seenByUser)
                _settings.NotifiedUpdateVersion = found.Version.ToString(3);
            else if (_announceTimer?.IsEnabled != true) // else a recording has just ended: the timer does it
                AnnounceIfDue();
        }

        /// <summary>
        /// Shows the "new version" notification if there is one the user has not been told
        /// about and the recorder is idle. Returns whether it was shown.
        /// </summary>
        public bool AnnounceIfDue()
        {
            UpdateManifest available = Available;
            if (available == null || _disposed)
                return false;

            string version = available.Version.ToString(3);
            if (string.Equals(_settings.NotifiedUpdateVersion, version, StringComparison.Ordinal))
                return false;

            // Not now: OnRecorderChanged comes back to it once the recorder is idle again.
            if (!_isRecorderIdle())
                return false;

            _settings.NotifiedUpdateVersion = version;
            _dialogs.ShowUpdateNotification(version, ShowWindow);
            return true;
        }

        private void OnRecorderChanged(object sender, PropertyChangedEventArgs e)
        {
            // Also with nothing to announce yet: a version found in the next seconds waits as well.
            if (_announceTimer == null)
                return;

            // Idle again: give the "saved" notification its moment first. Busy again: wait on.
            _announceTimer.Stop();
            if (_isRecorderIdle())
                _announceTimer.Start();
        }

        private void OnSettingsChanged(object sender, PropertyChangedEventArgs e)
        {
            // Switched on: do not make the user wait hours for the first look.
            if (e.PropertyName == nameof(AppSettings.CheckForUpdates) && _settings.CheckForUpdates && _checkTimer != null)
            {
                _checkTimer.Stop();
                _checkTimer.Interval = FirstCheckDelay;
                _checkTimer.Start();
            }
        }

        /// <summary>
        /// Opens the update window: on the version that is known, or looking for one now.
        /// Behind the menu item, the notification and the line in the settings flyout.
        /// </summary>
        [RelayCommand]
        public void ShowWindow()
        {
            if (!IsSupported)
                return;

            var viewModel = new UpdateViewModel(_service, _dialogs, _isRecorderIdle, _isPortable, Available,
                found => OnChecked(found, seenByUser: true), _log);
            viewModel.InstallerStarted += (s, e) => InstallerStarted?.Invoke(this, EventArgs.Empty);

            if (Available != null)
                _settings.NotifiedUpdateVersion = Available.Version.ToString(3);

            _dialogs.ShowUpdateWindow(viewModel);
        }

        private static string Format(string format, UpdateManifest manifest)
            => string.Format(CultureInfo.CurrentCulture, format, manifest.Version.ToString(3));

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _checkTimer?.Stop();
            _announceTimer?.Stop();
            if (_recorder != null)
                _recorder.PropertyChanged -= OnRecorderChanged;
            _settings.PropertyChanged -= OnSettingsChanged;
        }
    }
}
