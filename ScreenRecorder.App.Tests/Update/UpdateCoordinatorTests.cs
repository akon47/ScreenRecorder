using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Services;
using ScreenRecorder.ViewModels;
using Strings = ScreenRecorder.Properties.Resources;

namespace ScreenRecorder.AppTests.Update
{
    /// <summary>
    /// When the app looks for a new version and how the user gets to know about one: once,
    /// never in the middle of a recording, and quietly after that.
    /// </summary>
    [TestClass]
    public sealed class UpdateCoordinatorTests
    {
        private sealed class Recorder : INotifyPropertyChanged
        {
            public bool IsIdle { get; set; } = true;

            public event PropertyChangedEventHandler PropertyChanged;

            public void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("State"));
        }

        private sealed class Rig : IDisposable
        {
            public FakeUpdateService Service { get; } = new FakeUpdateService();
            public AppSettings Settings { get; } = new AppSettings();
            public FakeUpdateDialogs Dialogs { get; } = new FakeUpdateDialogs();
            public Recorder Recorder { get; } = new Recorder();
            public UpdateCoordinator Coordinator { get; }

            public Rig(bool portable = false, bool supported = true)
            {
                Service.IsSupported = supported;
                Coordinator = new UpdateCoordinator(Service, Settings, Dialogs, () => Recorder.IsIdle, Recorder, null, portable);
            }

            public TimeSpan Check() => Coordinator.CheckQuietlyAsync().Result;

            public void Dispose() => Coordinator.Dispose();
        }

        #region Finding a version

        [TestMethod]
        public void NothingNew_NothingIsShown()
        {
            using var rig = new Rig();

            TimeSpan next = rig.Check();

            Assert.AreEqual(UpdateCoordinator.CheckInterval, next);
            Assert.IsFalse(rig.Coordinator.IsUpdateAvailable);
            Assert.IsNull(rig.Coordinator.BannerText);
            Assert.AreEqual(Strings.UpdateCheckMenu, rig.Coordinator.MenuText);
            Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count);
        }

        [TestMethod]
        public void ANewVersion_IsAnnouncedOnce_AndThenOnlyShownWhereOneLooks()
        {
            using var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;
            var changed = new System.Collections.Generic.List<string>();
            rig.Coordinator.PropertyChanged += (s, e) => changed.Add(e.PropertyName);

            rig.Check();

            CollectionAssert.AreEqual(new[] { "3.3.0" }, rig.Dialogs.UpdateNotifications);
            Assert.AreEqual("3.3.0", rig.Settings.NotifiedUpdateVersion, "remembered across restarts");
            Assert.IsTrue(rig.Coordinator.IsUpdateAvailable);
            Assert.AreEqual(string.Format(Strings.UpdateToVersionFormat, "3.3.0"), rig.Coordinator.MenuText);
            Assert.AreEqual(string.Format(Strings.UpdateAvailableFormat, "3.3.0"), rig.Coordinator.BannerText);
            CollectionAssert.IsSubsetOf(
                new[] { nameof(UpdateCoordinator.IsUpdateAvailable), nameof(UpdateCoordinator.MenuText), nameof(UpdateCoordinator.BannerText) }, changed);

            // Six hours later, the next day, after a restart: the dot and the menu say it, no pop-up.
            rig.Check();
            rig.Check();
            Assert.AreEqual(1, rig.Dialogs.UpdateNotifications.Count);
            Assert.IsTrue(rig.Coordinator.IsUpdateAvailable);
        }

        [TestMethod]
        public void AVersionTheUserWasToldAboutInAnEarlierRun_IsNotAnnouncedAgain()
        {
            using var rig = new Rig();
            rig.Settings.NotifiedUpdateVersion = "3.3.0";
            rig.Service.Found = FakeUpdateService.Version330;

            rig.Check();

            Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count);
            Assert.IsTrue(rig.Coordinator.IsUpdateAvailable, "it is still there to be found");
        }

        [TestMethod]
        public void AnEvenNewerVersion_IsAnnouncedAgain()
        {
            using var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;
            rig.Check();

            rig.Service.Found = FakeUpdateService.Manifest("3.4.0");
            rig.Check();

            CollectionAssert.AreEqual(new[] { "3.3.0", "3.4.0" }, rig.Dialogs.UpdateNotifications);
            Assert.AreEqual("3.4.0", rig.Settings.NotifiedUpdateVersion);
        }

        [TestMethod]
        public void ClickingTheNotification_OpensTheUpdateWindowOnThatVersion()
        {
            using var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;
            rig.Check();

            rig.Dialogs.UpdateNotificationClicks.Single()();

            UpdateViewModel window = rig.Dialogs.UpdateWindows.Single();
            Assert.AreEqual(UpdateStage.Available, window.Stage, "no second look-up: the version is known");
            Assert.IsTrue(window.CanInstall);
        }

        #endregion

        #region Not while recording

        [TestMethod]
        public void WhileSomethingIsBeingRecorded_TheAnnouncementWaits()
        {
            using var rig = new Rig();
            rig.Recorder.IsIdle = false;
            rig.Service.Found = FakeUpdateService.Version330;

            rig.Check();

            Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count, "nothing pops up over a recording");
            Assert.AreEqual(string.Empty, rig.Settings.NotifiedUpdateVersion, "not counted as told");
            Assert.IsTrue(rig.Coordinator.IsUpdateAvailable);

            Assert.IsFalse(rig.Coordinator.AnnounceIfDue(), "still recording");

            rig.Recorder.IsIdle = true;
            Assert.IsTrue(rig.Coordinator.AnnounceIfDue());
            CollectionAssert.AreEqual(new[] { "3.3.0" }, rig.Dialogs.UpdateNotifications);

            Assert.IsFalse(rig.Coordinator.AnnounceIfDue(), "and only once");
        }

        [TestMethod]
        public void FoundRightAfterARecording_DoesNotReplaceItsSavedNotification()
        {
            StaRunner.Run(() =>
            {
                using var rig = new Rig();
                rig.Coordinator.Start();
                rig.Recorder.IsIdle = false;
                rig.Recorder.Raise();
                rig.Recorder.IsIdle = true;
                rig.Recorder.Raise(); // saved: its notification is up now

                rig.Service.Found = FakeUpdateService.Version330;
                rig.Check();

                Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count);
                Assert.IsTrue(rig.Coordinator.IsUpdateAvailable, "told a little later, by the timer");
            });
        }

        [TestMethod]
        public void AnnounceIfDue_WithNothingNew_DoesNothing()
        {
            using var rig = new Rig();

            Assert.IsFalse(rig.Coordinator.AnnounceIfDue());
            Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count);
        }

        #endregion

        #region Switched off, failing, unsupported

        [TestMethod]
        public void SwitchedOffInTheSettings_NothingIsLookedUp()
        {
            using var rig = new Rig();
            rig.Settings.CheckForUpdates = false;
            rig.Service.Found = FakeUpdateService.Version330;

            TimeSpan next = rig.Check();

            Assert.AreEqual(0, rig.Service.Checks, "no request leaves the PC");
            Assert.AreEqual(UpdateCoordinator.CheckInterval, next);
            Assert.IsFalse(rig.Coordinator.IsUpdateAvailable);

            // Asking by hand still works.
            rig.Coordinator.ShowWindow();
            rig.Dialogs.UpdateWindows.Single().StartAsync().Wait();
            Assert.AreEqual(1, rig.Service.Checks);
            Assert.IsTrue(rig.Coordinator.IsUpdateAvailable);
        }

        [TestMethod]
        public void AFailedCheck_IsRetriedAtGrowingIntervals_AndNeverReadsAsAnUpdate()
        {
            using var rig = new Rig();
            rig.Service.CheckError = new HttpRequestException("offline");

            var waits = new[] { rig.Check(), rig.Check(), rig.Check(), rig.Check(), rig.Check(), rig.Check() };

            CollectionAssert.AreEqual(new[]
            {
                TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10),
                TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30),
            }, waits);
            Assert.IsFalse(rig.Coordinator.IsUpdateAvailable);
            Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count, "a background failure is not the user's problem");

            // Back online: the normal rhythm, and the count starts over.
            rig.Service.CheckError = null;
            Assert.AreEqual(UpdateCoordinator.CheckInterval, rig.Check());
            rig.Service.CheckError = new HttpRequestException("offline again");
            Assert.AreEqual(TimeSpan.FromSeconds(30), rig.Check());
        }

        [TestMethod]
        public void AFailedCheck_KeepsWhatWasFoundBefore()
        {
            using var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;
            rig.Check();

            rig.Service.CheckError = new IOException("offline");
            rig.Check();

            Assert.IsTrue(rig.Coordinator.IsUpdateAvailable);
        }

        [TestMethod]
        public void InABuildThatCannotVerifyUpdates_NothingHappensAtAll()
        {
            using var rig = new Rig(supported: false);
            rig.Service.Found = FakeUpdateService.Version330;

            Assert.IsFalse(rig.Coordinator.IsSupported);
            rig.Check();
            rig.Coordinator.ShowWindow();

            Assert.AreEqual(0, rig.Service.Checks);
            Assert.AreEqual(0, rig.Dialogs.UpdateWindows.Count);
            Assert.IsFalse(rig.Coordinator.IsUpdateAvailable);
        }

        #endregion

        #region The update window

        [TestMethod]
        public void TheMenuItem_OpensTheWindow_WhichLooksForAVersion_AndTheResultShowsEverywhere()
        {
            using var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;

            rig.Coordinator.ShowWindowCommand.Execute(null);
            UpdateViewModel window = rig.Dialogs.UpdateWindows.Single();
            Assert.AreEqual(UpdateStage.Checking, window.Stage);
            window.StartAsync().Wait();

            Assert.AreEqual(UpdateStage.Available, window.Stage);
            Assert.IsTrue(rig.Coordinator.IsUpdateAvailable, "the dot and the menu follow a manual check too");
            Assert.AreEqual("3.3.0", rig.Settings.NotifiedUpdateVersion, "the user has seen it: no pop-up later");
            Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count);

            rig.Check();
            Assert.AreEqual(0, rig.Dialogs.UpdateNotifications.Count);
        }

        [TestMethod]
        public void AManualCheckThatFindsNothing_ClearsAStaleOffer()
        {
            using var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;
            rig.Check();

            // The release was withdrawn (or this copy was updated some other way).
            rig.Service.Found = null;
            rig.Check();

            Assert.IsFalse(rig.Coordinator.IsUpdateAvailable);
            Assert.AreEqual(Strings.UpdateCheckMenu, rig.Coordinator.MenuText);
        }

        [TestMethod]
        public void WhenTheInstallerHasStarted_TheAppIsToldToClose()
        {
            using var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;
            rig.Check();
            int closeRequests = 0;
            rig.Coordinator.InstallerStarted += (s, e) => closeRequests++;

            rig.Coordinator.ShowWindow();
            rig.Dialogs.UpdateWindows.Single().InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(1, rig.Service.Launches);
            Assert.AreEqual(1, closeRequests);
        }

        [TestMethod]
        public void ThePortableCopy_IsPointedToTheDownloadPage()
        {
            using var rig = new Rig(portable: true);
            rig.Service.Found = FakeUpdateService.Version330;
            rig.Check();

            rig.Coordinator.ShowWindow();
            UpdateViewModel window = rig.Dialogs.UpdateWindows.Single();

            Assert.IsTrue(window.IsPortable);
            Assert.IsFalse(window.CanInstall);
            Assert.IsTrue(window.CanOpenDownloadPage);
        }

        #endregion

        #region "Updated to…"

        [TestMethod]
        public void FirstRunEver_SaysNothing_ButRemembersTheVersion()
        {
            using var rig = new Rig();

            rig.Coordinator.AnnounceUpdated();

            Assert.AreEqual(0, rig.Dialogs.UpdatedNotifications.Count);
            Assert.AreEqual("3.2.0", rig.Settings.LastRunVersion);
        }

        [TestMethod]
        public void RunningANewerVersionThanLastTime_SaysSoOnce()
        {
            using var rig = new Rig();
            rig.Settings.LastRunVersion = "3.1.0";

            rig.Coordinator.AnnounceUpdated();
            rig.Coordinator.AnnounceUpdated();

            CollectionAssert.AreEqual(new[] { "3.2.0" }, rig.Dialogs.UpdatedNotifications);
            Assert.AreEqual("3.2.0", rig.Settings.LastRunVersion);
        }

        [TestMethod]
        [DataRow("3.2.0", DisplayName = "the same version")]
        [DataRow("3.5.0", DisplayName = "an older build started after a newer one")]
        public void NotNewerThanLastTime_SaysNothing(string lastRun)
        {
            using var rig = new Rig();
            rig.Settings.LastRunVersion = lastRun;

            rig.Coordinator.AnnounceUpdated();

            Assert.AreEqual(0, rig.Dialogs.UpdatedNotifications.Count);
            Assert.AreEqual("3.2.0", rig.Settings.LastRunVersion);
        }

        #endregion

        /// <summary>
        /// The app's own wiring: the settings flyout gets the one coordinator, which follows
        /// the one recording service and writes to the log next to the settings.
        /// </summary>
        [TestMethod]
        public void TheAppsContainer_WiresTheUpdateServices()
        {
            StaRunner.Run(() =>
            {
                using var temp = new TempDirectory();
                using Microsoft.Extensions.DependencyInjection.ServiceProvider services = App.ConfigureServices(temp.Path);

                var coordinator = (UpdateCoordinator)services.GetService(typeof(UpdateCoordinator));
                var settings = (SettingsViewModel)services.GetService(typeof(SettingsViewModel));
                var update = (IUpdateService)services.GetService(typeof(IUpdateService));
                var log = (FileLog)services.GetService(typeof(FileLog));

                Assert.IsNotNull(coordinator);
                Assert.AreSame(coordinator, settings.Update, "the flyout shows the coordinator's state");
                Assert.AreEqual(update.IsSupported, coordinator.IsSupported);
                Assert.AreEqual(AppConstants.Version, update.CurrentVersion);
                Assert.AreEqual(Path.Combine(temp.Path, FileLog.FileName), log.FilePath);
            });
        }

        /// <summary>
        /// The installer script and the app refer to the same things by name: the switch the
        /// app starts the installer with, the mutex that tells the installer the app is still
        /// running, and the event that asks the app to quit.
        /// </summary>
        [TestMethod]
        public void TheInstallerScript_AndTheApp_UseTheSameNames()
        {
            string script = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Installers", "Setup.nsi"));

            StringAssert.Contains(script, "\"" + UpdateService.InstallerArguments + "\"");
            StringAssert.Contains(script, "!define PRODUCT_NAME \"" + AppConstants.AppName + "\"");
            StringAssert.Contains(script, "!define APP_MUTEX \"${PRODUCT_NAME}\"", "the single-instance mutex is named after the app");
            Assert.AreEqual(AppConstants.AppName + ".Quit", App.QuitEventName);
            StringAssert.Contains(script, "!define APP_QUIT_EVENT \"${PRODUCT_NAME}.Quit\"");

            // A program started by the (elevated) installer must not inherit its rights.
            Assert.IsFalse(script.Contains("MUI_FINISHPAGE_RUN \"$INSTDIR"), "the finish page must start the app through LaunchApp");
            StringAssert.Contains(script, "!define MUI_FINISHPAGE_RUN_FUNCTION LaunchApp");

            // What the release tooling and the verifier call the installer.
            string build = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Installers", "build_setup.bat"));
            StringAssert.Contains(build, "INSTALLER_NAME=ScreenRecorder_Setup_v%VERSION%");
            Assert.AreEqual("ScreenRecorder_Setup_v3.3.0.exe", UpdateVerifier.InstallerFileName(new Version(3, 3, 0)));
        }
    }
}
