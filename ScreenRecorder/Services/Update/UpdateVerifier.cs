using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenRecorder.Services
{
    /// <summary>
    /// What a release says about its installer (<c>update.json</c>), once its signature has
    /// been checked. These are the only values about an update that are trusted.
    /// </summary>
    public sealed class UpdateManifest
    {
        public string App { get; }
        public Version Version { get; }

        /// <summary>File name of the installer among the release's files.</summary>
        public string File { get; }

        public long Size { get; }

        /// <summary>SHA-256 of the installer, hexadecimal.</summary>
        public string Sha256 { get; }

        public UpdateManifest(string app, Version version, string file, long size, string sha256)
        {
            App = app;
            Version = version;
            File = file;
            Size = size;
            Sha256 = sha256;
        }
    }

    /// <summary>Why an update is not trusted.</summary>
    public enum UpdateFailure
    {
        /// <summary>The release has no manifest or no signature.</summary>
        MissingSignature,

        /// <summary>The signature matches none of the keys this app knows.</summary>
        BadSignature,

        /// <summary>Properly signed, but not a manifest of this app's installer.</summary>
        WrongContent,

        /// <summary>The downloaded installer is not the file the manifest describes.</summary>
        FileMismatch,
    }

    /// <summary>An update could not be verified and is not installed. There is no way around it.</summary>
    public sealed class UpdateVerificationException : Exception
    {
        public UpdateFailure Reason { get; }

        public UpdateVerificationException(UpdateFailure reason, string detail) : base(detail)
        {
            Reason = reason;
        }
    }

    /// <summary>
    /// Decides whether a downloaded installer may be run.
    /// <para>
    /// A release carries, next to the installer, a manifest (<c>update.json</c>: app id,
    /// version, file name, size, SHA-256) and its signature (<c>update.json.sig</c>). The
    /// release workflow signs with a private key that exists only as a repository secret
    /// (ECDSA P-256 / SHA-256); the app contains the public key. The installer itself is not
    /// code-signed, so this is what stands between a swapped download — a hijacked connection,
    /// a tampered release — and a program that runs with administrator rights.
    /// </para>
    /// <para>
    /// The order matters: the signature first; only then is the manifest read and checked to
    /// be this app's, with a file name of the one shape installers have; and at the end the
    /// downloaded file is compared with the size and hash from the manifest.
    /// </para>
    /// </summary>
    public static class UpdateVerifier
    {
        /// <summary>
        /// This app's id (the winget one). A manifest of another app signed with the same key
        /// is not accepted.
        /// </summary>
        public const string AppId = "kimhwan.ScreenRecorder";

        public const string ManifestName = "update.json";
        public const string SignatureName = "update.json.sig";

        /// <summary>
        /// The only file name a manifest may give: the one releases always use, so nothing
        /// with a path or another extension can be slipped in.
        /// </summary>
        private static readonly Regex InstallerName = new Regex(
            @"^ScreenRecorder_Setup_v(\d+\.\d+\.\d+)\.exe$", RegexOptions.CultureInvariant);

        private static readonly Lazy<IReadOnlyList<byte[]>> Embedded = new Lazy<IReadOnlyList<byte[]>>(LoadEmbeddedKeys);

        /// <summary>
        /// The public keys built into the app (SubjectPublicKeyInfo), from
        /// <c>Installers\update-keys\*.pub</c>. There may be several: a key is replaced by
        /// first shipping a version that also knows the new one. None = updates cannot be
        /// verified, so none are offered.
        /// </summary>
        public static IReadOnlyList<byte[]> TrustedKeys => Embedded.Value;

        /// <summary>The installer's file name for a version.</summary>
        public static string InstallerFileName(Version version)
            => "ScreenRecorder_Setup_v" + version.ToString(3) + ".exe";

        /// <summary>
        /// Checks the manifest's signature and returns what it says; throws
        /// <see cref="UpdateVerificationException"/> when it is not to be trusted.
        /// </summary>
        /// <param name="manifest">The bytes of update.json exactly as downloaded (they are what was signed).</param>
        /// <param name="signature">The text of update.json.sig (Base64), or null.</param>
        /// <param name="keys">The trusted public keys.</param>
        public static UpdateManifest Verify(byte[] manifest, string signature, IEnumerable<byte[]> keys)
        {
            if (manifest == null || manifest.Length == 0 || string.IsNullOrWhiteSpace(signature))
                throw new UpdateVerificationException(UpdateFailure.MissingSignature, "The release has no signed update manifest.");

            byte[] signatureBytes;
            try
            {
                signatureBytes = Convert.FromBase64String(signature.Trim().Trim('\uFEFF'));
            }
            catch (FormatException)
            {
                throw new UpdateVerificationException(UpdateFailure.BadSignature, "The update signature is not valid Base64.");
            }

            if (keys == null || !keys.Any(key => IsSignedBy(manifest, signatureBytes, key)))
                throw new UpdateVerificationException(UpdateFailure.BadSignature, "The update manifest is not signed by a trusted key.");

            // From here on the manifest's content is trusted.
            UpdateManifest parsed = Parse(manifest)
                ?? throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest cannot be read.");

            if (!string.Equals(parsed.App, AppId, StringComparison.Ordinal))
                throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest is for another app.");

            Match name = InstallerName.Match(parsed.File);
            if (!name.Success || name.Groups[1].Value != parsed.Version.ToString(3))
                throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest names an unexpected file.");

            if (parsed.Size <= 0 || parsed.Sha256.Length != 64 || !parsed.Sha256.All(Uri.IsHexDigit))
                throw new UpdateVerificationException(UpdateFailure.WrongContent, "The update manifest has no usable size or hash.");

            return parsed;
        }

        /// <summary>
        /// Checks that a downloaded installer is the one the manifest describes (size and
        /// SHA-256); throws <see cref="UpdateVerificationException"/> otherwise. Run the file
        /// while still holding the handle that was checked — closed and opened again, it could
        /// have been replaced in between.
        /// </summary>
        public static void VerifyFile(Stream installer, UpdateManifest manifest)
        {
            if (installer.Length != manifest.Size)
            {
                throw new UpdateVerificationException(UpdateFailure.FileMismatch,
                    $"The installer is {installer.Length} bytes, the signed manifest says {manifest.Size}.");
            }

            installer.Position = 0;
            string hash;
            using (SHA256 sha = SHA256.Create())
                hash = Convert.ToHexString(sha.ComputeHash(installer));

            if (!string.Equals(hash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateVerificationException(UpdateFailure.FileMismatch, "The installer does not match the hash in the signed manifest.");
        }

        private static bool IsSignedBy(byte[] data, byte[] signature, byte[] publicKey)
        {
            try
            {
                using ECDsa ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(publicKey, out _);

                // r and s side by side, 64 bytes (IEEE P1363) — what the signing script produces.
                return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            catch (CryptographicException)
            {
                return false; // a key or signature that cannot be read "does not match"
            }
        }

        private static UpdateManifest Parse(byte[] manifest)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(manifest);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                if (!root.TryGetProperty("app", out JsonElement app) || app.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("file", out JsonElement file) || file.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("size", out JsonElement size) || !size.TryGetInt64(out long bytes)
                    || !root.TryGetProperty("sha256", out JsonElement sha) || sha.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                // Exactly major.minor.patch.
                if (!Version.TryParse(version.GetString(), out Version parsed) || parsed.Build < 0 || parsed.Revision >= 0)
                    return null;

                return new UpdateManifest(app.GetString(), parsed, file.GetString(), bytes, sha.GetString());
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// The key in a public-key file: one Base64 block; lines starting with <c>#</c> and
        /// PEM header / footer lines are skipped. Null when it is not Base64.
        /// </summary>
        public static byte[] ParseKey(string text)
        {
            if (text == null)
                return null;

            string base64 = string.Concat(text.Split('\n')
                .Select(line => line.Trim().Trim('\uFEFF'))
                .Where(line => line.Length > 0 && line[0] != '#' && line[0] != '-'));
            try
            {
                return base64.Length > 0 ? Convert.FromBase64String(base64) : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static IReadOnlyList<byte[]> LoadEmbeddedKeys()
        {
            Assembly assembly = typeof(UpdateVerifier).Assembly;
            var keys = new List<byte[]>();
            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (!name.StartsWith("UpdateKey.", StringComparison.Ordinal))
                    continue;

                using Stream stream = assembly.GetManifestResourceStream(name);
                if (stream == null)
                    continue;

                using var reader = new StreamReader(stream, Encoding.UTF8);
                byte[] key = ParseKey(reader.ReadToEnd());
                if (key != null)
                    keys.Add(key);
            }

            return keys;
        }
    }
}
