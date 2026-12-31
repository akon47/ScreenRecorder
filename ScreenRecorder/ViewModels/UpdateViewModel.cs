using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenRecorder.Encoder;
using ScreenRecorder.Services;

namespace ScreenRecorder.ViewModels
{
    /// <summary>Where the update window is.</summary>
    public enum UpdateStage
    {
        Checking,
        UpToDate,
        Available,
        Downloading,

        /// <summary>The installer was started; the app is about to close.</summary>
        Starting,

        Failed,
    }

    /// <summary>
    /// The update window: looks for a new version (unless one is already known), offers it,
    /// downloads it with a progress bar and hands over to the installer. One thing on screen
    /// at a time — a line of text, at most a progress bar, one or two buttons.
    /// Nothing is downloaded before the user says so, and nothing is installed while a
    /// recording is under way.
    /// </summary>
    public sealed partial class UpdateViewModel : ObservableObject
    {
        private readonly IUpdateService _service;
        private readonly IDialogService _dialogs;
        private readonly Func<bool> _canInstallNow;
        private readonly Action<UpdateManifest> _onChecked;
        private readonly IEngineLog _log;

        private UpdateManifest _manifest;
        private CancellationTokenSource _cancellation;
        private bool _failedWhileInstalling;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsWorking))]
        [NotifyPropertyChangedFor(nameof(IsDownloading))]
        [NotifyPropertyChangedFor(nameof(CanInstall))]
        [NotifyPropertyChangedFor(nameof(CanOpenDownloadPage))]
        [NotifyPropertyChangedFor(nameof(CanRetry))]
        [NotifyPropertyChangedFor(nameof(CanSeeReleaseNotes))]
        [NotifyPropertyChangedFor(nameof(CanClose))]
        private UpdateStage _stage = UpdateStage.Checking;

        /// <summary>The one line that says where things are.</summary>
        [ObservableProperty]
        private string _message;

        /// <summary>A second, quieter line: a hint or what to do about a failure. May be null.</summary>
        [ObservableProperty]
        private string _detail;

        /// <summary>Download progress, 0..1.</summary>
        [ObservableProperty]
        private double _progress;

        /// <summary>The portable copy cannot be updated by the installer: it is pointed to the download page.</summary>
        public bool IsPortable { get; }

        public bool IsWorking => Stage == UpdateStage.Checking || Stage == UpdateStage.Downloading || Stage == UpdateStage.Starting;
        public bool IsDownloading => Stage == UpdateStage.Downloading;
        public bool CanInstall => Stage == UpdateStage.Available && !IsPortable;
        public bool CanOpenDownloadPage => Stage == UpdateStage.Available && IsPortable;
        public bool CanRetry => Stage == UpdateStage.Failed;
        public bool CanSeeReleaseNotes => Stage == UpdateStage.Available;
        public bool CanClose => Stage != UpdateStage.Downloading && Stage != UpdateStage.Starting;

        /// <summary>The window should close.</summary>
        public event EventHandler CloseRequested;

        /// <summary>The installer is running and waits for the app to exit.</summary>
        public event EventHandler InstallerStarted;

        /// <param name="canInstallNow">False while a recording is under way (or about to be).</param>
        /// <param name="known">A new version that was already found, or null to look now.</param>
        /// <param name="onChecked">Told the outcome of every check (the new version, or null).</param>
        public UpdateViewModel(IUpdateService service, IDialogService dialogs, Func<bool> canInstallNow, bool isPortable,
            UpdateManifest known = null, Action<UpdateManifest> onChecked = null, IEngineLog log = null)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _canInstallNow = canInstallNow ?? (() => true);
            _onChecked = onChecked;
            _log = log;
            IsPortable = isPortable;

            if (known != null)
                ShowAvailable(known);
            else
                Message = Properties.Resources.UpdateChecking;
        }

        /// <summary>Looks for a new version unless one was handed in.</summary>
        public Task StartAsync() => _manifest != null ? Task.CompletedTask : CheckAsync();

        /// <summary>
        /// The user asked for the window again while it is open: an answer that may be hours
        /// old is looked up anew, anything else stays as it is.
        /// </summary>
        public Task CheckAgainAsync()
            => Stage == UpdateStage.UpToDate || (Stage == UpdateStage.Failed && !_failedWhileInstalling) ? CheckAsync() : Task.CompletedTask;

        [RelayCommand(AllowConcurrentExecutions = true)]
        private Task RetryAsync() => _failedWhileInstalling && _manifest != null ? InstallAsync() : CheckAsync();

        private async Task CheckAsync()
        {
            Stage = UpdateStage.Checking;
            Message = Properties.Resources.UpdateChecking;
            Detail = null;
            _failedWhileInstalling = false;

            using var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            try
            {
                UpdateManifest found = await _service.CheckAsync(cancellation.Token);
                _onChecked?.Invoke(found);

                if (found != null)
                {
                    ShowAvailable(found);
                }
                else
                {
                    _manifest = null;
                    Stage = UpdateStage.UpToDate;
                    Message = Format(Properties.Resources.UpdateUpToDateFormat, _service.CurrentVersion.ToString(3));
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // The window was closed while checking.
            }
            catch (Exception ex)
            {
                _log.Note("Update check failed", ex);
                Fail(ex is UpdateVerificationException
                    ? Properties.Resources.UpdateNotVerified
                    : Properties.Resources.UpdateCheckFailed);
            }
            finally
            {
                if (ReferenceEquals(_cancellation, cancellation))
                    _cancellation = null;
            }
        }

        private void ShowAvailable(UpdateManifest manifest)
        {
            _manifest = manifest;
            Stage = UpdateStage.Available;
            Message = Format(Properties.Resources.UpdateAvailableFormat, manifest.Version.ToString(3));
            Detail = IsPortable ? Properties.Resources.UpdatePortableHint : Properties.Resources.UpdateInstallHint;
        }

        [RelayCommand(AllowConcurrentExecutions = true)]
        private async Task InstallAsync()
        {
            UpdateManifest manifest = _manifest;
            if (manifest == null || IsPortable || Stage == UpdateStage.Downloading || Stage == UpdateStage.Starting)
                return;

            if (!_canInstallNow())
            {
                ShowAvailable(manifest);
                Detail = Properties.Resources.UpdateBusyRecording;
                return;
            }

            Stage = UpdateStage.Downloading;
            Message = Format(Properties.Resources.UpdateDownloadingFormat, manifest.Version.ToString(3));
            Detail = null;
            Progress = 0;
            _failedWhileInstalling = false;

            using var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            VerifiedInstaller installer = null;
            try
            {
                var progress = new Progress<double>(value => Progress = Math.Clamp(value, 0, 1));
                installer = await _service.DownloadAsync(manifest, progress, cancellation.Token);

                // Cancelled while the finished download was being checked.
                cancellation.Token.ThrowIfCancellationRequested();

                // The download took a while: a recording may have been started meanwhile
                // (the shortcuts work whatever window is open). Starting the installer now
                // would end it.
                if (!_canInstallNow())
                {
                    installer.Dispose();
                    ShowAvailable(manifest);
                    Detail = Properties.Resources.UpdateBusyRecording;
                    return;
                }

                Stage = UpdateStage.Starting;
                Message = Properties.Resources.UpdateStarting;
                _service.Launch(installer);
                installer = null; // stays open until this process exits: what runs is what was checked

                _log.Note($"Installer for {manifest.Version.ToString(3)} started; closing for the update");
                InstallerStarted?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException)
            {
                // Cancelled here, or the Windows permission prompt was declined: the offer stands.
                installer?.Dispose();
                ShowAvailable(manifest);
            }
            catch (Exception ex)
            {
                installer?.Dispose();
                _log.Note($"Update to {manifest.Version.ToString(3)} failed", ex);
                _failedWhileInstalling = true;
                Fail(ex is UpdateVerificationException
                    ? Properties.Resources.UpdateNotVerified
                    : Properties.Resources.UpdateDownloadFailed);
            }
            finally
            {
                if (ReferenceEquals(_cancellation, cancellation))
                    _cancellation = null;
            }
        }

        private void Fail(string message)
        {
            Stage = UpdateStage.Failed;
            Message = message;
            Detail = null;
        }

        /// <summary>Stops a download; the offer stays.</summary>
        [RelayCommand]
        private void Cancel() => _cancellation?.Cancel();

        [RelayCommand]
        private void OpenReleasePage() => _dialogs.OpenUrl(_service.ReleasePageUrl(_manifest?.Version));

        [RelayCommand]
        private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>The window is going away: whatever is still running is abandoned.</summary>
        public void OnWindowClosed() => _cancellation?.Cancel();

        private static string Format(string format, string value)
            => string.Format(CultureInfo.CurrentCulture, format, value);
    }
}
