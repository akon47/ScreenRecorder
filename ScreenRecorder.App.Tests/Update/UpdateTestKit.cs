using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ScreenRecorder.Services;
using ScreenRecorder.ViewModels;

namespace ScreenRecorder.AppTests.Update
{
    /// <summary>A signing key made for one test, and manifests signed with it.</summary>
    internal sealed class TestSigningKey : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();

        public byte[][] Trusted => new[] { PublicKey };

        /// <summary>The signature the release tooling produces: r and s side by side, as Base64.</summary>
        public string Sign(byte[] manifest)
            => Convert.ToBase64String(_key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        public static byte[] Manifest(string version, byte[] installer, string app = UpdateVerifier.AppId, string file = null)
        {
            file ??= "ScreenRecorder_Setup_v" + version + ".exe";
            string sha = Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant();
            return Encoding.UTF8.GetBytes(
                "{\"app\":\"" + app + "\",\"version\":\"" + version + "\",\"file\":\"" + file + "\",\"size\":" + installer.Length + ",\"sha256\":\"" + sha + "\"}");
        }

        public void Dispose() => _key.Dispose();
    }

    /// <summary>A web server that knows a few addresses.</summary>
    internal sealed class FakeWeb : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new Dictionary<string, Func<HttpResponseMessage>>();

        public List<string> Requests { get; } = new List<string>();

        public string UserAgent { get; private set; }

        public void Serve(string url, byte[] body) => _routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

        /// <summary>Answers, sends a little, and then nothing more - without ending the connection.</summary>
        public void ServeAndStall(string url)
            => _routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) };

        private sealed class StalledStream : System.IO.MemoryStream
        {
            private bool _begun;

            public StalledStream() : base(new byte[100]) { }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_begun)
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                _begun = true;
                return Read(buffer.Span.Slice(0, 10));
            }
        }

        public void Serve(string url, string body) => Serve(url, Encoding.ASCII.GetBytes(body));

        public void Fail(string url, HttpStatusCode status) => _routes[url] = () => new HttpResponseMessage(status);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri.AbsoluteUri;
            lock (Requests)
                Requests.Add(url);
            UserAgent = request.Headers.UserAgent.ToString();

            return Task.FromResult(_routes.TryGetValue(url, out Func<HttpResponseMessage> respond)
                ? respond()
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>An update service that answers what the test tells it to.</summary>
    internal sealed class FakeUpdateService : IUpdateService
    {
        public bool IsSupported { get; set; } = true;

        public Version CurrentVersion { get; set; } = new Version(3, 2, 0);

        /// <summary>What the next checks find (null = up to date).</summary>
        public UpdateManifest Found { get; set; }

        public Exception CheckError { get; set; }
        public Exception DownloadError { get; set; }
        public Exception LaunchError { get; set; }

        public int Checks { get; private set; }
        public int Downloads { get; private set; }
        public int Launches { get; private set; }

        /// <summary>Runs in the middle of a download (after the first progress report).</summary>
        public Action DuringDownload { get; set; }

        /// <summary>When set, a download does not finish until this does (or it is cancelled).</summary>
        public TaskCompletionSource<bool> DownloadGate { get; set; }

        public Task<UpdateManifest> CheckAsync(CancellationToken cancellation)
        {
            Checks++;
            return CheckError != null ? Task.FromException<UpdateManifest>(CheckError) : Task.FromResult(Found);
        }

        public async Task<VerifiedInstaller> DownloadAsync(UpdateManifest manifest, IProgress<double> progress, CancellationToken cancellation)
        {
            Downloads++;
            progress?.Report(0.5);
            DuringDownload?.Invoke();

            if (DownloadGate != null)
            {
                using (cancellation.Register(() => DownloadGate.TrySetCanceled(cancellation)))
                    await DownloadGate.Task;
            }

            if (DownloadError != null)
                throw DownloadError;

            return new VerifiedInstaller(@"C:\nowhere\" + manifest.File, manifest, null);
        }

        public void Launch(VerifiedInstaller installer)
        {
            Launches++;
            if (LaunchError != null)
                throw LaunchError;
        }

        public string ReleasePageUrl(Version version)
            => version == null ? "https://example.invalid/releases/latest" : "https://example.invalid/releases/tag/" + version.ToString(3);

        public static UpdateManifest Version330 { get; } = Manifest("3.3.0");

        public static UpdateManifest Manifest(string version)
            => new UpdateManifest(UpdateVerifier.AppId, Version.Parse(version), "ScreenRecorder_Setup_v" + version + ".exe", 1000, new string('a', 64));
    }

    /// <summary>The dialogs an update can show, recorded.</summary>
    internal sealed class FakeUpdateDialogs : IDialogService
    {
        public List<string> UpdateNotifications { get; } = new List<string>();
        public List<Action> UpdateNotificationClicks { get; } = new List<Action>();
        public List<string> UpdatedNotifications { get; } = new List<string>();
        public List<UpdateViewModel> UpdateWindows { get; } = new List<UpdateViewModel>();
        public List<string> OpenedUrls { get; } = new List<string>();

        public void ShowUpdateNotification(string version, Action onClick)
        {
            UpdateNotifications.Add(version);
            UpdateNotificationClicks.Add(onClick);
        }

        public void ShowUpdatedNotification(string version) => UpdatedNotifications.Add(version);
        public void ShowUpdateWindow(UpdateViewModel viewModel) => UpdateWindows.Add(viewModel);
        public void OpenUrl(string url) => OpenedUrls.Add(url);

        public List<string> Errors { get; } = new List<string>();
        public List<string> OpenedFolders { get; } = new List<string>();

        public void ShowError(string message) => Errors.Add(message);
        public string PickFolder(string description, string initialPath) => null;
        public ScreenRecorder.Region.RegionSelectionResult SelectRegion(ScreenRecorder.Region.RegionSelectionMode initialMode, out ScreenRecorder.Region.RegionSelectionMode lastMode)
        {
            lastMode = initialMode;
            return null;
        }

        public void ShowShortcutEditor(IReadOnlyList<ScreenRecorder.Shortcut.ShortcutBinding> shortcuts) { }
        public void OpenFolder(string folder, string selectFile = null) => OpenedFolders.Add(folder);
        public void ShowSavedNotification(string filePath) { }
    }
}
