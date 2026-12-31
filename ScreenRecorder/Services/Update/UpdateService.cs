using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenRecorder.Services
{
    /// <summary>
    /// A downloaded installer that was checked against the signed manifest. The file stays
    /// open — readable by others, writable by nobody — until it has been started or thrown
    /// away, so what runs is what was checked.
    /// </summary>
    public sealed class VerifiedInstaller : IDisposable
    {
        private FileStream _handle;

        public string Path { get; }
        public UpdateManifest Manifest { get; }

        internal VerifiedInstaller(string path, UpdateManifest manifest, FileStream handle)
        {
            Path = path;
            Manifest = manifest;
            _handle = handle;
        }

        public void Dispose()
        {
            _handle?.Dispose();
            _handle = null;
        }
    }

    /// <summary>Looking for a new version, fetching it and starting its installer.</summary>
    public interface IUpdateService
    {
        /// <summary>
        /// False when the build has no key to verify updates with (a development build):
        /// nothing is checked and nothing is offered.
        /// </summary>
        bool IsSupported { get; }

        Version CurrentVersion { get; }

        /// <summary>
        /// The newest release when it is newer than this build, null when this build is up to
        /// date. Throws when that could not be found out (no connection, a release whose
        /// manifest is not properly signed...) — "could not check" is never "up to date".
        /// </summary>
        Task<UpdateManifest> CheckAsync(CancellationToken cancellation);

        /// <summary>Downloads and verifies the installer; <paramref name="progress"/> gets 0..1.</summary>
        Task<VerifiedInstaller> DownloadAsync(UpdateManifest manifest, IProgress<double> progress, CancellationToken cancellation);

        /// <summary>
        /// Starts the installer in update mode (it waits for this app to exit, installs
        /// without questions and starts the app again). Throws
        /// <see cref="OperationCanceledException"/> when the user turned the Windows
        /// permission prompt down.
        /// </summary>
        void Launch(VerifiedInstaller installer);

        /// <summary>Web page of a release (what is new; the downloads for the portable copy).</summary>
        string ReleasePageUrl(Version version);
    }

    /// <summary>
    /// Updates from the project's GitHub releases. Nothing but two small files is fetched to
    /// look for a version: the newest release's manifest and its signature, by the address
    /// that always leads to the newest release — no API, no account, no rate limit.
    /// </summary>
    public sealed class UpdateService : IUpdateService, IDisposable
    {
        public const string RepositoryUrl = "https://github.com/akon47/ScreenRecorder";

        /// <summary>The installer's switch for an update started by the app.</summary>
        public const string InstallerArguments = "/UPDATE";

        /// <summary>The manifest and its signature are tiny; anything larger is not one.</summary>
        private const int MaxSmallFileBytes = 64 * 1024;

        private const int ErrorCancelled = 1223; // the user declined the elevation prompt

        private readonly HttpClient _http;
        private readonly string _baseUrl;
        private readonly IReadOnlyList<byte[]> _keys;
        private readonly string _downloadFolder;
        private readonly Func<ProcessStartInfo, Process> _start;

        /// <summary>A download that brings nothing for this long has failed (a dead connection says nothing).</summary>
        internal TimeSpan StallLimit { get; set; } = TimeSpan.FromSeconds(60);

        public Version CurrentVersion { get; }

        public bool IsSupported => _keys.Count > 0;

        public UpdateService() : this(AppConstants.Version, UpdateVerifier.TrustedKeys)
        {
        }

        /// <param name="handler">Transport (tests supply one); null = the network.</param>
        /// <param name="baseUrl">Where the releases are; null = the project's repository.</param>
        /// <param name="start">Starts the installer (tests supply one); null = really start it.</param>
        public UpdateService(Version currentVersion, IReadOnlyList<byte[]> keys, HttpMessageHandler handler = null,
            string baseUrl = null, string downloadFolder = null, Func<ProcessStartInfo, Process> start = null)
        {
            CurrentVersion = currentVersion ?? throw new ArgumentNullException(nameof(currentVersion));
            _keys = keys ?? Array.Empty<byte[]>();
            _baseUrl = (baseUrl ?? RepositoryUrl).TrimEnd('/');
            _downloadFolder = downloadFolder ?? Path.GetTempPath();
            _start = start ?? Process.Start;

            _http = handler != null ? new HttpClient(handler) : new HttpClient();
            _http.Timeout = Timeout.InfiniteTimeSpan; // every request carries its own time limit
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("ScreenRecorder/" + CurrentVersion.ToString(3));
        }

        public string ReleasePageUrl(Version version)
            => version == null ? _baseUrl + "/releases/latest" : _baseUrl + "/releases/tag/" + version.ToString(3);

        public async Task<UpdateManifest> CheckAsync(CancellationToken cancellation)
        {
            if (!IsSupported)
                return null;

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(30));

            // A newest release without a manifest (one made before updates were signed) has
            // nothing to offer: not an error.
            byte[] manifest = await FetchSmallAsync(LatestUrl(UpdateVerifier.ManifestName), limit.Token).ConfigureAwait(false);
            if (manifest == null)
                return null;

            byte[] signature = await FetchSmallAsync(LatestUrl(UpdateVerifier.SignatureName), limit.Token).ConfigureAwait(false);
            UpdateManifest verified = UpdateVerifier.Verify(
                manifest, signature == null ? null : Encoding.ASCII.GetString(signature), _keys);

            return verified.Version > CurrentVersion ? verified : null;
        }

        public async Task<VerifiedInstaller> DownloadAsync(UpdateManifest manifest, IProgress<double> progress, CancellationToken cancellation)
        {
            if (manifest == null)
                throw new ArgumentNullException(nameof(manifest));

            // Never backwards, whatever led here.
            if (manifest.Version <= CurrentVersion)
                throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update is not newer than this version.");

            string path = Path.Combine(_downloadFolder, manifest.File);
            string url = _baseUrl + "/releases/download/" + manifest.Version.ToString(3) + "/" + manifest.File;
            DeleteEarlierInstallers();

            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            stall.CancelAfter(StallLimit);
            try
            {
                using (HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using Stream source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                    using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);

                    byte[] buffer = new byte[1 << 16];
                    long received = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
                    {
                        stall.CancelAfter(StallLimit);
                        received += read;

                        // More than the signed size is not this file: stop at once.
                        if (received > manifest.Size)
                            throw new UpdateVerificationException(UpdateFailure.FileMismatch, "The download is larger than the signed manifest says.");

                        await target.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                        progress?.Report(received / (double)manifest.Size);
                    }
                }

                var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    UpdateVerifier.VerifyFile(handle, manifest);
                    return new VerifiedInstaller(path, manifest, handle);
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
            catch (OperationCanceledException ex) when (!cancellation.IsCancellationRequested)
            {
                TryDelete(path);
                throw new TimeoutException("The download stalled.", ex);
            }
            catch
            {
                TryDelete(path);
                throw;
            }
        }

        /// <summary>
        /// The installer has to outlive the app that started it, so nobody deletes it after an
        /// update; the next download does.
        /// </summary>
        private void DeleteEarlierInstallers()
        {
            try
            {
                foreach (string file in Directory.GetFiles(_downloadFolder, "ScreenRecorder_Setup_v*.exe"))
                    TryDelete(file);
            }
            catch
            {
                // Only a matter of tidiness.
            }
        }

        public void Launch(VerifiedInstaller installer)
        {
            if (installer == null)
                throw new ArgumentNullException(nameof(installer));

            try
            {
                // Through the shell: the installer asks for administrator rights itself.
                _start(new ProcessStartInfo(installer.Path, InstallerArguments) { UseShellExecute = true });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                throw new OperationCanceledException("The permission prompt was declined.", ex);
            }
        }

        private string LatestUrl(string fileName) => _baseUrl + "/releases/latest/download/" + fileName;

        /// <summary>A small file's bytes; null when the release does not have it (404).</summary>
        private async Task<byte[]> FetchSmallAsync(string url, CancellationToken cancellation)
        {
            using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            response.EnsureSuccessStatusCode();

            using Stream source = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int read;
            while ((read = await source.ReadAsync(chunk, cancellation).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxSmallFileBytes)
                    throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest is implausibly large.");
                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch { }
        }

        public void Dispose() => _http.Dispose();
    }
}
