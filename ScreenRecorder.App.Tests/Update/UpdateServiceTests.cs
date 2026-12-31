using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Services;

namespace ScreenRecorder.AppTests.Update
{
    /// <summary>Looking for a release, fetching its installer and starting it — against a fake web.</summary>
    [TestClass]
    public sealed class UpdateServiceTests
    {
        private const string Base = "https://example.invalid/app";
        private const string LatestManifest = Base + "/releases/latest/download/update.json";
        private const string LatestSignature = Base + "/releases/latest/download/update.json.sig";

        private static readonly byte[] Installer = Encoding.ASCII.GetBytes("MZ " + new string('x', 5000));

        private sealed class Rig : IDisposable
        {
            public TestSigningKey Key { get; } = new TestSigningKey();
            public FakeWeb Web { get; } = new FakeWeb();
            public TempDirectory Temp { get; } = new TempDirectory();
            public ProcessStartInfo Started { get; private set; }
            public Exception StartError { get; set; }

            public UpdateService Service(string current = "3.2.0", bool withKeys = true)
            {
                return new UpdateService(Version.Parse(current), withKeys ? Key.Trusted : Array.Empty<byte[]>(), Web, Base, Temp.Path,
                    info =>
                    {
                        if (StartError != null)
                            throw StartError;
                        Started = info;
                        return null;
                    });
            }

            /// <summary>Publishes a release: manifest, signature and installer.</summary>
            public void Publish(string version, byte[] installer = null)
            {
                installer ??= Installer;
                byte[] manifest = TestSigningKey.Manifest(version, installer);
                Web.Serve(LatestManifest, manifest);
                Web.Serve(LatestSignature, Key.Sign(manifest));
                Web.Serve($"{Base}/releases/download/{version}/ScreenRecorder_Setup_v{version}.exe", installer);
            }

            public void Dispose()
            {
                Key.Dispose();
                Temp.Dispose();
            }
        }

        #region Check

        [TestMethod]
        public void Check_ANewerRelease_IsReported()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();

            UpdateManifest found = service.CheckAsync(CancellationToken.None).Result;

            Assert.AreEqual(new Version(3, 3, 0), found.Version);
            CollectionAssert.AreEqual(new[] { LatestManifest, LatestSignature }, rig.Web.Requests, "two small files, nothing else");
            Assert.AreEqual("ScreenRecorder/3.2.0", rig.Web.UserAgent, "the request says nothing about the user or the machine");
        }

        [TestMethod]
        [DataRow("3.2.0", DisplayName = "the same version")]
        [DataRow("3.1.9", DisplayName = "an older version")]
        public void Check_NothingNewer_IsUpToDate(string published)
        {
            using var rig = new Rig();
            rig.Publish(published);
            using UpdateService service = rig.Service();

            Assert.IsNull(service.CheckAsync(CancellationToken.None).Result);
        }

        [TestMethod]
        public void Check_ComparesVersionsAsNumbers()
        {
            using var rig = new Rig();
            rig.Publish("3.10.0");
            using UpdateService service = rig.Service("3.9.5");

            Assert.AreEqual(new Version(3, 10, 0), service.CheckAsync(CancellationToken.None).Result.Version);
        }

        [TestMethod]
        public void Check_ANewestReleaseWithoutAManifest_HasNothingToOffer()
        {
            using var rig = new Rig();
            using UpdateService service = rig.Service();

            Assert.IsNull(service.CheckAsync(CancellationToken.None).Result);
            CollectionAssert.AreEqual(new[] { LatestManifest }, rig.Web.Requests);
        }

        [TestMethod]
        public void Check_AServerError_IsAFailure_NotUpToDate()
        {
            using var rig = new Rig();
            rig.Web.Fail(LatestManifest, HttpStatusCode.InternalServerError);
            using UpdateService service = rig.Service();

            var error = Assert.ThrowsException<AggregateException>(() => service.CheckAsync(CancellationToken.None).Wait());
            Assert.IsInstanceOfType(error.InnerException, typeof(HttpRequestException));
        }

        [TestMethod]
        public void Check_AManifestWithoutItsSignature_IsAFailure()
        {
            using var rig = new Rig();
            rig.Web.Serve(LatestManifest, TestSigningKey.Manifest("3.3.0", Installer));
            using UpdateService service = rig.Service();

            var error = Assert.ThrowsException<AggregateException>(() => service.CheckAsync(CancellationToken.None).Wait());
            Assert.AreEqual(UpdateFailure.MissingSignature, ((UpdateVerificationException)error.InnerException).Reason);
        }

        [TestMethod]
        public void Check_AManifestSignedBySomebodyElse_IsAFailure_AndNoUpdateIsAnnounced()
        {
            using var rig = new Rig();
            using var stranger = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("9.9.9", Installer);
            rig.Web.Serve(LatestManifest, manifest);
            rig.Web.Serve(LatestSignature, stranger.Sign(manifest));
            using UpdateService service = rig.Service();

            var error = Assert.ThrowsException<AggregateException>(() => service.CheckAsync(CancellationToken.None).Wait());
            Assert.AreEqual(UpdateFailure.BadSignature, ((UpdateVerificationException)error.InnerException).Reason);
        }

        [TestMethod]
        public void Check_AnImplausiblyLargeManifest_IsNotReadToTheEnd()
        {
            using var rig = new Rig();
            rig.Web.Serve(LatestManifest, new byte[200_000]);
            using UpdateService service = rig.Service();

            var error = Assert.ThrowsException<AggregateException>(() => service.CheckAsync(CancellationToken.None).Wait());
            Assert.IsInstanceOfType(error.InnerException, typeof(UpdateVerificationException));
        }

        [TestMethod]
        public void ABuildWithoutKeys_DoesNotCheckAtAll()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service(withKeys: false);

            Assert.IsFalse(service.IsSupported);
            Assert.IsNull(service.CheckAsync(CancellationToken.None).Result);
            Assert.AreEqual(0, rig.Web.Requests.Count, "nothing is asked when the answer could not be verified");
        }

        #endregion

        #region Download

        [TestMethod]
        public void Download_FetchesTheInstallerOfThatRelease_VerifiesIt_AndKeepsItFromBeingChanged()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            UpdateManifest manifest = service.CheckAsync(CancellationToken.None).Result;

            double last = 0;
            var progress = new SyncProgress(value => last = value);
            using VerifiedInstaller installer = service.DownloadAsync(manifest, progress, CancellationToken.None).Result;

            Assert.AreEqual(Path.Combine(rig.Temp.Path, "ScreenRecorder_Setup_v3.3.0.exe"), installer.Path);
            CollectionAssert.AreEqual(Installer, ReadShared(installer.Path));
            Assert.AreEqual(1.0, last, 1e-9, "progress ends at 100 %");
            Assert.AreEqual(Base + "/releases/download/3.3.0/ScreenRecorder_Setup_v3.3.0.exe", rig.Web.Requests.Last());

            // Checked and still held: nobody can write to it before it is started.
            Assert.ThrowsException<IOException>(() => File.WriteAllBytes(installer.Path, new byte[1]));
            Assert.ThrowsException<IOException>(() => File.Delete(installer.Path));
        }

        [TestMethod]
        public void Download_AFileThatIsNotTheSignedOne_IsRefusedAndDeleted()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            UpdateManifest manifest = service.CheckAsync(CancellationToken.None).Result;

            // Same size, different content — what a swapped download looks like.
            byte[] swapped = (byte[])Installer.Clone();
            swapped[100] ^= 0xFF;
            rig.Web.Serve(Base + "/releases/download/3.3.0/ScreenRecorder_Setup_v3.3.0.exe", swapped);

            var error = Assert.ThrowsException<AggregateException>(() => service.DownloadAsync(manifest, null, CancellationToken.None).Wait());
            Assert.AreEqual(UpdateFailure.FileMismatch, ((UpdateVerificationException)error.InnerException).Reason);
            Assert.AreEqual(0, Directory.GetFiles(rig.Temp.Path).Length, "a file that failed the check does not stay around");
        }

        [TestMethod]
        public void Download_MoreDataThanSigned_StopsAndLeavesNothing()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            UpdateManifest manifest = service.CheckAsync(CancellationToken.None).Result;
            rig.Web.Serve(Base + "/releases/download/3.3.0/ScreenRecorder_Setup_v3.3.0.exe", new byte[Installer.Length * 20]);

            var error = Assert.ThrowsException<AggregateException>(() => service.DownloadAsync(manifest, null, CancellationToken.None).Wait());
            Assert.AreEqual(UpdateFailure.FileMismatch, ((UpdateVerificationException)error.InnerException).Reason);
            Assert.AreEqual(0, Directory.GetFiles(rig.Temp.Path).Length);
        }

        [TestMethod]
        public void Download_AMissingInstaller_IsAFailure_AndLeavesNothing()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            UpdateManifest manifest = service.CheckAsync(CancellationToken.None).Result;
            rig.Web.Fail(Base + "/releases/download/3.3.0/ScreenRecorder_Setup_v3.3.0.exe", HttpStatusCode.NotFound);

            var error = Assert.ThrowsException<AggregateException>(() => service.DownloadAsync(manifest, null, CancellationToken.None).Wait());
            Assert.IsInstanceOfType(error.InnerException, typeof(HttpRequestException));
            Assert.AreEqual(0, Directory.GetFiles(rig.Temp.Path).Length);
        }

        [TestMethod]
        public void Download_NeverGoesBackwards()
        {
            using var rig = new Rig();
            rig.Publish("3.1.0");
            using UpdateService service = rig.Service("3.2.0");
            byte[] bytes = TestSigningKey.Manifest("3.1.0", Installer);
            UpdateManifest older = UpdateVerifier.Verify(bytes, rig.Key.Sign(bytes), rig.Key.Trusted);

            var error = Assert.ThrowsException<AggregateException>(() => service.DownloadAsync(older, null, CancellationToken.None).Wait());
            Assert.AreEqual(UpdateFailure.WrongContent, ((UpdateVerificationException)error.InnerException).Reason);
            Assert.AreEqual(0, rig.Web.Requests.Count);
        }

        [TestMethod, Timeout(30_000)]
        public void Download_ThatStalls_FailsInsteadOfWaitingForever()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            service.StallLimit = TimeSpan.FromMilliseconds(300);
            UpdateManifest manifest = service.CheckAsync(CancellationToken.None).Result;
            rig.Web.ServeAndStall(Base + "/releases/download/3.3.0/ScreenRecorder_Setup_v3.3.0.exe");

            var error = Assert.ThrowsException<AggregateException>(() => service.DownloadAsync(manifest, null, CancellationToken.None).Wait());

            Assert.IsInstanceOfType(error.InnerException, typeof(TimeoutException), "not a cancellation: nobody cancelled");
            Assert.AreEqual(0, Directory.GetFiles(rig.Temp.Path).Length);
        }

        [TestMethod]
        public void Download_RemovesTheInstallersOfEarlierUpdates_AndNothingElse()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            UpdateManifest manifest = service.CheckAsync(CancellationToken.None).Result;
            File.WriteAllText(rig.Temp.File("ScreenRecorder_Setup_v3.1.0.exe"), "old");
            File.WriteAllText(rig.Temp.File("other.exe"), "not ours");

            using VerifiedInstaller installer = service.DownloadAsync(manifest, null, CancellationToken.None).Result;

            CollectionAssert.AreEquivalent(new[] { "ScreenRecorder_Setup_v3.3.0.exe", "other.exe" },
                Array.ConvertAll(Directory.GetFiles(rig.Temp.Path), Path.GetFileName));
        }

        [TestMethod]
        public void Download_Cancelled_LeavesNothing()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            UpdateManifest manifest = service.CheckAsync(CancellationToken.None).Result;

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            var error = Assert.ThrowsException<AggregateException>(() => service.DownloadAsync(manifest, null, cancellation.Token).Wait());
            Assert.IsInstanceOfType(error.InnerException, typeof(OperationCanceledException));
            Assert.AreEqual(0, Directory.GetFiles(rig.Temp.Path).Length);
        }

        #endregion

        #region Launch

        [TestMethod]
        public void Launch_StartsTheInstallerInUpdateMode_ThroughTheShell()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            using VerifiedInstaller installer = service.DownloadAsync(service.CheckAsync(CancellationToken.None).Result, null, CancellationToken.None).Result;

            service.Launch(installer);

            Assert.AreEqual(installer.Path, rig.Started.FileName);
            Assert.AreEqual("/UPDATE", rig.Started.Arguments);
            Assert.IsTrue(rig.Started.UseShellExecute, "the shell asks for administrator rights; CreateProcess would just fail");
        }

        [TestMethod]
        public void Launch_PermissionPromptDeclined_IsACancellation_NotAnError()
        {
            using var rig = new Rig();
            rig.Publish("3.3.0");
            using UpdateService service = rig.Service();
            using VerifiedInstaller installer = service.DownloadAsync(service.CheckAsync(CancellationToken.None).Result, null, CancellationToken.None).Result;

            rig.StartError = new Win32Exception(1223);
            Assert.ThrowsException<OperationCanceledException>(() => service.Launch(installer));

            rig.StartError = new Win32Exception(2);
            Assert.ThrowsException<Win32Exception>(() => service.Launch(installer));
        }

        #endregion

        [TestMethod]
        public void ReleasePage_IsThatVersionsPage_OrTheNewestOne()
        {
            using var rig = new Rig();
            using UpdateService service = rig.Service();

            Assert.AreEqual(Base + "/releases/tag/3.3.0", service.ReleasePageUrl(new Version(3, 3, 0)));
            Assert.AreEqual(Base + "/releases/latest", service.ReleasePageUrl(null));
        }

        [TestMethod]
        public void TheRealService_PointsAtTheProjectsRepository()
        {
            using var service = new UpdateService();

            Assert.AreEqual("https://github.com/akon47/ScreenRecorder/releases/latest", service.ReleasePageUrl(null));
            Assert.AreEqual(UpdateVerifier.TrustedKeys.Count > 0, service.IsSupported);
            Assert.AreEqual(3, service.CurrentVersion.ToString().Split('.').Length, "major.minor.patch");
        }

        private static byte[] ReadShared(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }

        /// <summary>Progress that reports on the calling thread (Progress&lt;T&gt; posts to a context).</summary>
        private sealed class SyncProgress : IProgress<double>
        {
            private readonly Action<double> _report;

            public SyncProgress(Action<double> report) => _report = report;

            public void Report(double value) => _report(value);
        }
    }
}
