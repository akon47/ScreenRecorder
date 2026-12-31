using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.Services;
using ScreenRecorder.ViewModels;
using Strings = ScreenRecorder.Properties.Resources;

namespace ScreenRecorder.AppTests.Update
{
    /// <summary>The update window, stage by stage.</summary>
    [TestClass]
    public sealed class UpdateViewModelTests
    {
        private sealed class Rig
        {
            public FakeUpdateService Service { get; } = new FakeUpdateService();
            public FakeUpdateDialogs Dialogs { get; } = new FakeUpdateDialogs();
            public bool RecorderIdle { get; set; } = true;
            public int InstallerStarted { get; private set; }
            public int CloseRequests { get; private set; }
            public UpdateManifest LastChecked { get; private set; }
            public int CheckedCalls { get; private set; }

            public UpdateViewModel Create(UpdateManifest known = null, bool portable = false)
            {
                var viewModel = new UpdateViewModel(Service, Dialogs, () => RecorderIdle, portable, known, found =>
                {
                    CheckedCalls++;
                    LastChecked = found;
                });
                viewModel.InstallerStarted += (s, e) => InstallerStarted++;
                viewModel.CloseRequested += (s, e) => CloseRequests++;
                return viewModel;
            }
        }

        private static void AssertButtons(UpdateViewModel vm, bool install = false, bool page = false, bool retry = false, bool close = true, bool downloading = false)
        {
            Assert.AreEqual(install, vm.CanInstall, "Update button");
            Assert.AreEqual(page, vm.CanOpenDownloadPage, "Open download page button");
            Assert.AreEqual(retry, vm.CanRetry, "Try again button");
            Assert.AreEqual(close, vm.CanClose, "Close button");
            Assert.AreEqual(downloading, vm.IsDownloading, "progress bar and Cancel button");
        }

        #region Checking

        [TestMethod]
        public void Opens_Checking_ThenUpToDate()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create();

            Assert.AreEqual(UpdateStage.Checking, vm.Stage);
            Assert.AreEqual(Strings.UpdateChecking, vm.Message);
            Assert.IsTrue(vm.IsWorking);
            AssertButtons(vm);

            vm.StartAsync().Wait();

            Assert.AreEqual(UpdateStage.UpToDate, vm.Stage);
            Assert.AreEqual(string.Format(Strings.UpdateUpToDateFormat, "3.2.0"), vm.Message);
            Assert.IsNull(vm.Detail);
            Assert.IsFalse(vm.IsWorking);
            AssertButtons(vm);
            Assert.AreEqual(1, rig.CheckedCalls);
            Assert.IsNull(rig.LastChecked);
        }

        [TestMethod]
        public void Opens_Checking_ThenOffersTheNewVersion()
        {
            var rig = new Rig();
            rig.Service.Found = FakeUpdateService.Version330;
            UpdateViewModel vm = rig.Create();

            vm.StartAsync().Wait();

            Assert.AreEqual(UpdateStage.Available, vm.Stage);
            Assert.AreEqual(string.Format(Strings.UpdateAvailableFormat, "3.3.0"), vm.Message);
            Assert.AreEqual(Strings.UpdateInstallHint, vm.Detail);
            Assert.IsTrue(vm.CanSeeReleaseNotes);
            AssertButtons(vm, install: true);
            Assert.AreSame(FakeUpdateService.Version330, rig.LastChecked);
            Assert.AreEqual(0, rig.Service.Downloads, "nothing is downloaded before the user says so");
        }

        [TestMethod]
        public void OpenedOnAKnownVersion_DoesNotLookAgain()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.StartAsync().Wait();

            Assert.AreEqual(UpdateStage.Available, vm.Stage);
            Assert.AreEqual(0, rig.Service.Checks);
        }

        [TestMethod]
        public void ACheckThatFails_SaysSo_AndCanBeTriedAgain()
        {
            var rig = new Rig();
            rig.Service.CheckError = new HttpRequestException("no route to host");
            UpdateViewModel vm = rig.Create();

            vm.StartAsync().Wait();

            Assert.AreEqual(UpdateStage.Failed, vm.Stage);
            Assert.AreEqual(Strings.UpdateCheckFailed, vm.Message);
            AssertButtons(vm, retry: true);
            Assert.AreEqual(0, rig.CheckedCalls, "a failed check is not a result");

            rig.Service.CheckError = null;
            rig.Service.Found = FakeUpdateService.Version330;
            vm.RetryCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(UpdateStage.Available, vm.Stage);
            Assert.AreEqual(2, rig.Service.Checks);
        }

        [TestMethod]
        public void AReleaseThatIsNotProperlySigned_IsReportedAsSuch()
        {
            var rig = new Rig();
            rig.Service.CheckError = new UpdateVerificationException(UpdateFailure.BadSignature, "bad");
            UpdateViewModel vm = rig.Create();

            vm.StartAsync().Wait();

            Assert.AreEqual(UpdateStage.Failed, vm.Stage);
            Assert.AreEqual(Strings.UpdateNotVerified, vm.Message);
        }

        #endregion

        #region Installing

        [TestMethod]
        public void Update_Downloads_StartsTheInstaller_AndAsksTheAppToClose()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);
            UpdateStage stageDuringDownload = default;
            string messageDuringDownload = null;
            bool closableDuringDownload = true;
            rig.Service.DuringDownload = () =>
            {
                stageDuringDownload = vm.Stage;
                messageDuringDownload = vm.Message;
                closableDuringDownload = vm.CanClose;
            };

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(UpdateStage.Downloading, stageDuringDownload);
            Assert.AreEqual(string.Format(Strings.UpdateDownloadingFormat, "3.3.0"), messageDuringDownload);
            Assert.IsFalse(closableDuringDownload, "while downloading the one button is Cancel");

            Assert.AreEqual(UpdateStage.Starting, vm.Stage);
            Assert.AreEqual(Strings.UpdateStarting, vm.Message);
            AssertButtons(vm, close: false);
            Assert.AreEqual(1, rig.Service.Launches);
            Assert.AreEqual(1, rig.InstallerStarted);
        }

        [TestMethod]
        public void Update_WhileRecording_IsNotStarted()
        {
            var rig = new Rig { RecorderIdle = false };
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(UpdateStage.Available, vm.Stage);
            Assert.AreEqual(Strings.UpdateBusyRecording, vm.Detail);
            Assert.AreEqual(0, rig.Service.Downloads);
            Assert.AreEqual(0, rig.Service.Launches);
            AssertButtons(vm, install: true);

            // Recording over: the same button works.
            rig.RecorderIdle = true;
            vm.InstallCommand.ExecuteAsync(null).Wait();
            Assert.AreEqual(1, rig.Service.Launches);
        }

        [TestMethod]
        public void CancelledWhileTheFinishedDownloadIsChecked_TheInstallerIsNotStarted()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);
            rig.Service.DuringDownload = () => vm.CancelCommand.Execute(null); // too late for the download to notice

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(0, rig.Service.Launches);
            Assert.AreEqual(UpdateStage.Available, vm.Stage);
        }

        [TestMethod]
        public void AskedForAgain_AnOldAnswerIsLookedUpAnew_AnOfferStays()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create();
            vm.StartAsync().Wait();
            Assert.AreEqual(UpdateStage.UpToDate, vm.Stage);

            rig.Service.Found = FakeUpdateService.Version330; // released while the window stayed open
            vm.CheckAgainAsync().Wait();
            Assert.AreEqual(UpdateStage.Available, vm.Stage);

            int checks = rig.Service.Checks;
            vm.CheckAgainAsync().Wait();
            Assert.AreEqual(checks, rig.Service.Checks);
        }

        [TestMethod]
        public void ARecordingStartedDuringTheDownload_IsNotCutOffByTheInstaller()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);
            rig.Service.DuringDownload = () => rig.RecorderIdle = false; // the global shortcut, say

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(1, rig.Service.Downloads);
            Assert.AreEqual(0, rig.Service.Launches, "the installer would close the app in the middle of the recording");
            Assert.AreEqual(0, rig.InstallerStarted);
            Assert.AreEqual(UpdateStage.Available, vm.Stage);
            Assert.AreEqual(Strings.UpdateBusyRecording, vm.Detail);
        }

        [TestMethod]
        public void DecliningTheWindowsPermissionPrompt_LeavesTheOfferStanding()
        {
            var rig = new Rig();
            rig.Service.LaunchError = new OperationCanceledException();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(UpdateStage.Available, vm.Stage);
            Assert.AreEqual(Strings.UpdateInstallHint, vm.Detail);
            Assert.AreEqual(0, rig.InstallerStarted, "the app stays open");
            AssertButtons(vm, install: true);
        }

        [TestMethod]
        public void ADownloadThatFails_SaysSo_AndTryAgainDownloadsAgain()
        {
            var rig = new Rig();
            rig.Service.DownloadError = new IOException("connection reset");
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(UpdateStage.Failed, vm.Stage);
            Assert.AreEqual(Strings.UpdateDownloadFailed, vm.Message);
            AssertButtons(vm, retry: true);
            Assert.AreEqual(0, rig.Service.Launches);

            rig.Service.DownloadError = null;
            vm.RetryCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(2, rig.Service.Downloads, "Try again repeats the download, not the look-up");
            Assert.AreEqual(0, rig.Service.Checks);
            Assert.AreEqual(1, rig.Service.Launches);
        }

        [TestMethod]
        public void ADownloadThatDoesNotMatchTheSignedManifest_IsNotInstalled()
        {
            var rig = new Rig();
            rig.Service.DownloadError = new UpdateVerificationException(UpdateFailure.FileMismatch, "hash");
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(UpdateStage.Failed, vm.Stage);
            Assert.AreEqual(Strings.UpdateNotVerified, vm.Message);
            Assert.AreEqual(0, rig.Service.Launches);
            Assert.AreEqual(0, rig.InstallerStarted);
        }

        [TestMethod]
        public void AnInstallerThatCannotBeStarted_IsAFailure_AndTheAppStaysOpen()
        {
            var rig = new Rig();
            rig.Service.LaunchError = new System.ComponentModel.Win32Exception(5);
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.InstallCommand.ExecuteAsync(null).Wait();

            Assert.AreEqual(UpdateStage.Failed, vm.Stage);
            Assert.AreEqual(0, rig.InstallerStarted);
        }

        [TestMethod, Timeout(30_000)]
        public void Cancel_StopsTheDownload_AndTheOfferStays()
        {
            var rig = new Rig();
            rig.Service.DownloadGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            Task install = vm.InstallCommand.ExecuteAsync(null);
            Assert.AreEqual(UpdateStage.Downloading, vm.Stage);
            AssertButtons(vm, close: false, downloading: true);

            vm.CancelCommand.Execute(null);
            install.Wait();

            Assert.AreEqual(UpdateStage.Available, vm.Stage);
            Assert.AreEqual(0, rig.Service.Launches);
            AssertButtons(vm, install: true);
        }

        [TestMethod, Timeout(30_000)]
        public void ClosingTheWindow_AbandonsADownload()
        {
            var rig = new Rig();
            rig.Service.DownloadGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            Task install = vm.InstallCommand.ExecuteAsync(null);
            vm.OnWindowClosed();
            install.Wait();

            Assert.AreEqual(0, rig.Service.Launches);
        }

        [TestMethod]
        public void PressingUpdateTwice_DownloadsOnce()
        {
            var rig = new Rig();
            rig.Service.DownloadGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            Task first = vm.InstallCommand.ExecuteAsync(null);
            Task second = vm.InstallCommand.ExecuteAsync(null);
            rig.Service.DownloadGate.SetResult(true);
            Task.WaitAll(first, second);

            Assert.AreEqual(1, rig.Service.Downloads);
            Assert.AreEqual(1, rig.Service.Launches);
        }

        #endregion

        #region Portable, links, closing

        [TestMethod]
        public void ThePortableCopy_GetsTheDownloadPage_NotTheInstaller()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330, portable: true);

            Assert.AreEqual(Strings.UpdatePortableHint, vm.Detail);
            AssertButtons(vm, page: true);

            vm.InstallCommand.ExecuteAsync(null).Wait();
            Assert.AreEqual(0, rig.Service.Downloads, "the installer is not for the portable copy");

            vm.OpenReleasePageCommand.Execute(null);
            CollectionAssert.AreEqual(new[] { "https://example.invalid/releases/tag/3.3.0" }, rig.Dialogs.OpenedUrls);
        }

        [TestMethod]
        public void WhatsNew_OpensThatReleasesPage()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.OpenReleasePageCommand.Execute(null);

            Assert.AreEqual("https://example.invalid/releases/tag/3.3.0", rig.Dialogs.OpenedUrls.Single());
        }

        [TestMethod]
        public void Close_AsksTheWindowToClose()
        {
            var rig = new Rig();
            UpdateViewModel vm = rig.Create(known: FakeUpdateService.Version330);

            vm.CloseCommand.Execute(null);

            Assert.AreEqual(1, rig.CloseRequests);
        }

        #endregion
    }
}
