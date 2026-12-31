using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using MediaEncoder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Models;
using ScreenRecorder.Region;
using ScreenRecorder.Services;
using ScreenRecorder.Shortcut;
using Strings = ScreenRecorder.Properties.Resources;

namespace ScreenRecorder.AppTests.Services
{
    /// <summary>
    /// The paths of the recording workflow that end before the engine starts: everything the
    /// user can get wrong, and cancelling. (Real recordings are covered by the engine tests.)
    /// </summary>
    [TestClass]
    public sealed class RecordingServiceTests
    {
        private sealed class FakeDialogs : IDialogService
        {
            public List<string> Errors { get; } = new List<string>();
            public int SelectRegionCalls { get; private set; }
            public RegionSelectionResult Selection { get; set; }
            public RegionSelectionMode LastMode { get; set; } = RegionSelectionMode.UserRegion;

            public void ShowError(string message) => Errors.Add(message);
            public string PickFolder(string description, string initialPath) => null;

            /// <summary>Runs while the picker is "open" (the real one pumps messages, so anything can happen then).</summary>
            public Action WhilePicking { get; set; }

            public RegionSelectionResult SelectRegion(RegionSelectionMode initialMode, out RegionSelectionMode lastMode)
            {
                SelectRegionCalls++;
                WhilePicking?.Invoke();
                lastMode = LastMode;
                return Selection;
            }

            public void ShowShortcutEditor(IReadOnlyList<ShortcutBinding> shortcuts) { }
            public void OpenFolder(string folder, string selectFile = null) { }
            public void ShowSavedNotification(string filePath) { }
            public void ShowUpdateNotification(string version, Action onClick) { }
            public void ShowUpdatedNotification(string version) { }
            public void ShowUpdateWindow(ScreenRecorder.ViewModels.UpdateViewModel viewModel) { }
            public void OpenUrl(string url) { }
        }

        private static void WithService(Action<AppSettings, FakeDialogs, RecordingService, TempDirectory> test)
        {
            StaRunner.Run(() =>
            {
                using var temp = new TempDirectory();
                var settings = new AppSettings { RecordDirectory = temp.Path };
                var dialogs = new FakeDialogs();
                using var service = new RecordingService(settings, dialogs, new CaptureExclusionService());

                test(settings, dialogs, service, temp);
            });
        }

        private static void AssertNothingRecorded(RecordingService service, TempDirectory temp)
        {
            Assert.AreEqual(RecordingState.Idle, service.State);
            Assert.IsTrue(service.IsIdle);
            Assert.IsFalse(service.IsBusy);
            Assert.AreEqual(0, Directory.GetFiles(temp.Path).Length, "no file may be left behind");
        }

        [TestMethod]
        public void NewService_IsIdle()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                Assert.AreEqual(RecordingState.Idle, service.State);
                Assert.IsFalse(service.IsRecording);
                Assert.IsFalse(service.IsPaused);
                Assert.IsFalse(service.IsCountdown);
                Assert.AreEqual(0, service.ElapsedSeconds);
            });
        }

        [TestMethod]
        public void PauseResumeStop_WhenIdle_DoNothing()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                service.Pause();
                service.Resume();
                service.Stop();

                AssertNothingRecorded(service, temp);
                Assert.AreEqual(0, dialogs.Errors.Count);
            });
        }

        [TestMethod]
        public void Start_NoRecordingFolderSet_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordDirectory = string.Empty;

                service.StartAsync().Wait();

                CollectionAssert.AreEqual(new[] { Strings.TheRecordingPathIsNotSet }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Start_RecordingFolderGone_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordDirectory = temp.File("removed");

                service.StartAsync().Wait();

                CollectionAssert.AreEqual(new[] { Strings.RecordingPathDoesNotExist }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Start_AudioOnly_WithEverySourceOff_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordSystemAudio = false;
                settings.RecordMicrophone = false;

                service.StartAsync(CaptureTarget.AudioOnly).Wait();

                CollectionAssert.AreEqual(new[] { Strings.AudioOnlyNeedsSource }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Start_AudioOnly_WithoutAnAudioCodec_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.AdvancedSettings = true;
                settings.AudioCodec = AudioCodec.None;

                service.StartAsync(CaptureTarget.AudioOnly).Wait();

                CollectionAssert.AreEqual(new[] { Strings.AudioOnlyNeedsSource }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Start_DisplayThatIsNoLongerConnected_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                service.StartAsync(CaptureTarget.ForDisplay(@"\\.\DISPLAY_THAT_DOES_NOT_EXIST")).Wait();

                CollectionAssert.AreEqual(new[] { Strings.DisplayNotFound }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Start_SelectionCancelled_IsSilent_AndRemembersTheSelectorMode()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RegionSelectionMode = RegionSelectionMode.UserRegion;
                dialogs.Selection = null;
                dialogs.LastMode = RegionSelectionMode.WindowRegion;

                service.StartAsync(CaptureTarget.UserSelection).Wait();

                Assert.AreEqual(1, dialogs.SelectRegionCalls);
                Assert.AreEqual(0, dialogs.Errors.Count, "cancelling is not an error");
                Assert.AreEqual(RegionSelectionMode.WindowRegion, settings.RegionSelectionMode);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Start_SelectedAreaTooSmall_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                var tiny = new Rect(10, 10, 40, 30);
                dialogs.Selection = new RegionSelectionResult("display", tiny, tiny, IntPtr.Zero, RegionSelectionMode.UserRegion);

                service.StartAsync(CaptureTarget.UserSelection).Wait();

                CollectionAssert.AreEqual(new[] { Strings.RegionSizeError }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Start_AreaAcrossMonitorsTooSmall_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                // No single monitor (DeviceName null): the desktop rectangle is what counts.
                dialogs.Selection = new RegionSelectionResult(null, Rect.Empty, new Rect(2500, 10, 60, 60), IntPtr.Zero, RegionSelectionMode.UserRegion);

                service.StartAsync(CaptureTarget.UserSelection).Wait();

                CollectionAssert.AreEqual(new[] { Strings.RegionSizeError }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void StartWindow_WindowThatIsGone_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                service.StartWindowAsync(IntPtr.Zero).Wait();
                service.StartWindowAsync(new IntPtr(0x7FFFFFF0)).Wait(); // no such window

                CollectionAssert.AreEqual(new[] { Strings.WindowNotAvailable, Strings.WindowNotAvailable }, dialogs.Errors);
                Assert.AreEqual(0, dialogs.SelectRegionCalls, "a window from the list needs no picking on screen");
                AssertNothingRecorded(service, temp);
            });
        }

        // No such display: should this ever reach the engine, nothing real is recorded.
        private static RegionSelectionResult PickedWindow(IntPtr window)
        {
            var area = new Rect(0, 0, 640, 480);
            return new RegionSelectionResult("display", area, area, window, RegionSelectionMode.WindowRegion);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(1)]
        public void PickedWindow_GoneBeforeTheRecordingStarts_IsNotReplacedByTheScreenBehindIt(int delaySeconds)
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordDelay = delaySeconds;
                dialogs.Selection = PickedWindow(new IntPtr(0x7FFFFFF0)); // closed since it was picked

                Task start = service.StartAsync(CaptureTarget.UserSelection);
                Assert.IsTrue(start.Wait(TimeSpan.FromSeconds(10)));

                CollectionAssert.AreEqual(new[] { Strings.WindowNotAvailable }, dialogs.Errors);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void PickedWindow_Minimized_TellsTheUser()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                // Created minimized and off-screen, never activated.
                var window = new Window
                {
                    WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
                    WindowState = WindowState.Minimized, Left = -30000, Top = -30000, Width = 400, Height = 300,
                };
                window.Show();
                try
                {
                    dialogs.Selection = PickedWindow(new System.Windows.Interop.WindowInteropHelper(window).Handle);
                    service.StartAsync(CaptureTarget.UserSelection).Wait();

                    CollectionAssert.AreEqual(new[] { Strings.WindowNotAvailable }, dialogs.Errors);
                    AssertNothingRecorded(service, temp);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [TestMethod]
        public void WhilePicking_TheAppIsInUse_AndSaysSoWhenThatEnds()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                var told = new List<bool>();
                service.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(RecordingService.IsUnused))
                        told.Add(service.IsUnused);
                };
                bool whilePicking = true;
                dialogs.WhilePicking = () => whilePicking = service.IsUnused;

                Assert.IsTrue(service.IsUnused);
                service.StartAsync(CaptureTarget.UserSelection).Wait();

                Assert.IsFalse(whilePicking, "an update could be announced, or installed, over the picker");
                CollectionAssert.AreEqual(new[] { false, true }, told);
            });
        }

        [TestMethod]
        public void App_AsksTheUpdaterToWaitForThePicker()
        {
            string source = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "App.xaml.cs"));
            StringAssert.Contains(source, "() => recording.IsUnused");
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void FinishedRecording_IsAnnouncedAsSaved_OnlyWhenItIs(bool completed)
        {
            WithService((settings, dialogs, service, temp) =>
            {
                string file = temp.File("a.mp4");
                File.WriteAllText(file, "x");
                int saved = 0;
                service.RecordingSaved += (s, e) => saved++;

                service.FinishRecording(file, completed);
                StaRunner.PumpUntilIdle();

                Assert.AreEqual(completed ? 1 : 0, saved);
                CollectionAssert.AreEqual(completed ? Array.Empty<string>() : new[] { Strings.RecordingNotFinalized }, dialogs.Errors);
                Assert.AreEqual(file, service.LastSavedFile, "the folder of what there is can still be opened");
            });
        }

        [TestMethod]
        public void StartGif_AlwaysAsksForAnArea_EvenWhenADisplayIsConfigured()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.CaptureTarget = CaptureTarget.PrimaryDisplay;
                dialogs.Selection = null; // cancelled

                service.StartGifAsync().Wait();

                Assert.AreEqual(1, dialogs.SelectRegionCalls);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void RecordingEndedByAProblem_IsAnnouncedAfterItsMessage()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                string file = temp.File("a.mp4");
                File.WriteAllText(file, "x");
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                int errorsWhenSaved = -1;
                service.RecordingSaved += (s, e) => errorsWhenSaved = dialogs.Errors.Count;

                // The end of the recording is reported while the service is stopping it.
                typeof(RecordingService).GetField("_stopIsExplained", hidden).SetValue(service, true);
                service.FinishRecording(file, completed: true);
                Assert.AreEqual(-1, errorsWhenSaved, "a notification under the message cannot be clicked");
                Assert.AreEqual(file, typeof(RecordingService).GetField("_savedWhileExplained", hidden).GetValue(service));
            });
        }

        [TestMethod]
        public void Countdown_StopCancelsIt_AndNothingIsRecorded()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordDelay = 10;
                var area = new Rect(0, 0, 640, 480);
                dialogs.Selection = new RegionSelectionResult("display", area, area, IntPtr.Zero, RegionSelectionMode.UserRegion);

                Task start = service.StartAsync(CaptureTarget.UserSelection);

                Assert.AreEqual(RecordingState.Countdown, service.State);
                Assert.IsTrue(service.IsCountdown);
                Assert.AreEqual(10, service.CountdownSeconds);

                // A second start while counting down is ignored.
                service.StartAsync(CaptureTarget.UserSelection).Wait();
                Assert.AreEqual(1, dialogs.SelectRegionCalls);

                service.Stop();

                Assert.IsTrue(start.Wait(TimeSpan.FromSeconds(5)), "the cancelled countdown must end promptly");
                Assert.AreEqual(0, service.CountdownSeconds);
                Assert.AreEqual(0, dialogs.Errors.Count);
                AssertNothingRecorded(service, temp);
            });
        }

        #region A pick that waits for the start (RecordOnSelection off)

        // A whole display has no border to show, so these tests put no window on the desktop.
        private static RegionSelectionResult PickedDisplay()
            => new RegionSelectionResult("display", Rect.Empty, Rect.Empty, IntPtr.Zero, RegionSelectionMode.DisplayRegion);

        // An area does get a border window: its desktop position is far off-screen, so that
        // window never appears on the desktop either.
        private static RegionSelectionResult PickedArea()
        {
            return new RegionSelectionResult("display", new Rect(0, 0, 640, 480), new Rect(-30000, -30000, 640, 480),
                IntPtr.Zero, RegionSelectionMode.UserRegion);
        }

        [TestMethod]
        public void Pick_WithRecordOnSelectionOff_WaitsForTheStart()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                dialogs.Selection = PickedDisplay();

                service.StartAsync(CaptureTarget.UserSelection).Wait();

                Assert.AreEqual(RecordingState.Armed, service.State);
                Assert.IsTrue(service.IsArmed);
                Assert.IsFalse(service.IsIdle);
                Assert.IsTrue(service.IsBusy, "Stop must be available: it lets the pick go");
                Assert.IsTrue(service.CanPrepare, "nothing is recorded yet: settings and picking stay open");
                Assert.AreEqual(RecordingKind.Video, service.CurrentKind);
                Assert.AreEqual(0, Directory.GetFiles(temp.Path).Length);

                service.Stop();

                AssertNothingRecorded(service, temp);
                Assert.IsTrue(service.CanPrepare);
                Assert.AreEqual(0, dialogs.Errors.Count);
            });
        }

        [TestMethod]
        public void Pick_ForAGif_WaitsAsAGif()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                dialogs.Selection = PickedDisplay();

                service.StartGifAsync().Wait();

                Assert.AreEqual(RecordingState.Armed, service.State);
                Assert.AreEqual(RecordingKind.Gif, service.CurrentKind);

                service.Stop();
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void ConfiguredTarget_NeverWaits_OnlyAPickDoes()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                settings.RecordDelay = 10;

                Task start = service.StartAsync(CaptureTarget.PrimaryDisplay);

                Assert.AreEqual(RecordingState.Countdown, service.State, "the record button on a configured display starts at once");
                Assert.IsFalse(service.CanPrepare);

                service.Stop();
                Assert.IsTrue(start.Wait(TimeSpan.FromSeconds(5)));
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void WaitingPick_Start_RunsTheCountdown_AndCancellingGoesBackToWaiting()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                settings.RecordDelay = 10;
                dialogs.Selection = PickedArea(); // with its border, which the countdown keeps

                service.StartAsync(CaptureTarget.UserSelection).Wait();
                Assert.AreEqual(RecordingState.Armed, service.State);

                // The record button (no target): starts what is waiting, without picking again.
                Task start = service.StartAsync();

                Assert.AreEqual(RecordingState.Countdown, service.State);
                Assert.AreEqual(10, service.CountdownSeconds);
                Assert.AreEqual(1, dialogs.SelectRegionCalls);

                service.Stop();

                Assert.IsTrue(start.Wait(TimeSpan.FromSeconds(5)), "the cancelled countdown must end promptly");
                Assert.AreEqual(RecordingState.Armed, service.State, "cancelling the countdown keeps the pick");
                Assert.AreEqual(0, Directory.GetFiles(temp.Path).Length);

                service.Stop();

                AssertNothingRecorded(service, temp);
                Assert.AreEqual(0, dialogs.Errors.Count);
            });
        }

        [TestMethod]
        public void WaitingPick_PickingAgain_ReplacesIt_AndCancellingThatLetsItGo()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                dialogs.Selection = PickedDisplay();

                service.StartAsync(CaptureTarget.UserSelection).Wait();
                service.StartGifAsync().Wait();

                Assert.AreEqual(2, dialogs.SelectRegionCalls);
                Assert.AreEqual(RecordingState.Armed, service.State);
                Assert.AreEqual(RecordingKind.Gif, service.CurrentKind, "the new pick is what waits now");

                dialogs.Selection = null; // cancelled
                service.StartAsync(CaptureTarget.UserSelection).Wait();

                Assert.AreEqual(3, dialogs.SelectRegionCalls);
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void WaitingPick_Start_WithTheFolderGone_TellsTheUser_AndKeepsWaiting()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                dialogs.Selection = PickedDisplay();
                service.StartAsync(CaptureTarget.UserSelection).Wait();

                // Settings stay open while the pick waits.
                settings.RecordDirectory = temp.File("removed");
                service.StartAsync().Wait();

                CollectionAssert.AreEqual(new[] { Strings.RecordingPathDoesNotExist }, dialogs.Errors);
                Assert.AreEqual(RecordingState.Armed, service.State, "fix the folder and start again");

                service.Stop();
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Shortcut_GoesThroughTheWholeRound_PickStartStop()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                settings.RecordDelay = 10;
                dialogs.Selection = PickedDisplay();

                service.ToggleSelectionAsync(RecordingKind.Gif).Wait();
                Assert.AreEqual(RecordingState.Armed, service.State, "first press: pick");
                Assert.AreEqual(RecordingKind.Gif, service.CurrentKind);

                Task start = service.ToggleSelectionAsync(RecordingKind.Gif);
                Assert.AreEqual(RecordingState.Countdown, service.State, "second press: start");
                Assert.AreEqual(1, dialogs.SelectRegionCalls);

                service.ToggleSelectionAsync(RecordingKind.Gif).Wait();
                Assert.IsTrue(start.Wait(TimeSpan.FromSeconds(5)));
                Assert.AreEqual(RecordingState.Armed, service.State, "third press: stop (here: the countdown)");

                // The other kind's keys do not start a GIF: they pick anew, for a video.
                service.ToggleSelectionAsync(RecordingKind.Video).Wait();
                Assert.AreEqual(2, dialogs.SelectRegionCalls);
                Assert.AreEqual(RecordingState.Armed, service.State);
                Assert.AreEqual(RecordingKind.Video, service.CurrentKind);

                service.Stop();
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void Shortcut_WithRecordOnSelectionOn_PicksAndStartsAtOnce_ThenStops()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordDelay = 10;
                dialogs.Selection = PickedDisplay();

                Task start = service.ToggleSelectionAsync(RecordingKind.Video);
                Assert.AreEqual(RecordingState.Countdown, service.State);

                service.ToggleSelectionAsync(RecordingKind.Video).Wait();
                Assert.IsTrue(start.Wait(TimeSpan.FromSeconds(5)));
                AssertNothingRecorded(service, temp);
            });
        }

        [TestMethod]
        public void StartWhileThePickerIsOpen_IsIgnored()
        {
            WithService((settings, dialogs, service, temp) =>
            {
                settings.RecordOnSelection = false;
                dialogs.Selection = PickedDisplay();
                dialogs.WhilePicking = () =>
                {
                    // A shortcut pressed while the picker is up.
                    service.ToggleSelectionAsync(RecordingKind.Gif).Wait();
                    service.StartAsync().Wait();
                };

                service.StartAsync(CaptureTarget.UserSelection).Wait();

                Assert.AreEqual(1, dialogs.SelectRegionCalls, "no second picker on top of the first");
                Assert.AreEqual(RecordingState.Armed, service.State);
                Assert.AreEqual(RecordingKind.Video, service.CurrentKind);

                service.Stop();
                AssertNothingRecorded(service, temp);
            });
        }

        #endregion

        [TestMethod]
        public void DiskGuard_UnusablePath_NeverBlocksARecording()
        {
            Assert.IsFalse(RecordingService.IsDiskAlmostFull(null));
            Assert.IsFalse(RecordingService.IsDiskAlmostFull(string.Empty));
            Assert.IsFalse(RecordingService.IsDiskAlmostFull(@"\\server-that-does-not-exist\share\clip.mp4"));
        }

        [TestMethod]
        public void Constructor_RejectsMissingDependencies()
        {
            StaRunner.Run(() =>
            {
                var settings = new AppSettings();
                var dialogs = new FakeDialogs();
                var exclusion = new CaptureExclusionService();

                Assert.ThrowsException<ArgumentNullException>(() => new RecordingService(null, dialogs, exclusion));
                Assert.ThrowsException<ArgumentNullException>(() => new RecordingService(settings, null, exclusion));
                Assert.ThrowsException<ArgumentNullException>(() => new RecordingService(settings, dialogs, null));
            });
        }
    }
}
