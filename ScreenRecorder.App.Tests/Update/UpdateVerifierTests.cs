using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Services;

namespace ScreenRecorder.AppTests.Update
{
    /// <summary>
    /// What stands between a downloaded file and running it with administrator rights: only an
    /// installer described by a manifest that carries a trusted signature gets through.
    /// </summary>
    [TestClass]
    public sealed class UpdateVerifierTests
    {
        private static readonly byte[] Installer = Encoding.ASCII.GetBytes("MZ this stands in for an installer");

        private static UpdateFailure FailureOf(Action action)
            => Assert.ThrowsException<UpdateVerificationException>(action).Reason;

        [TestMethod]
        public void ASignedManifest_IsAccepted_AndItsValuesAreReturned()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);

            UpdateManifest verified = UpdateVerifier.Verify(manifest, key.Sign(manifest), key.Trusted);

            Assert.AreEqual(UpdateVerifier.AppId, verified.App);
            Assert.AreEqual(new Version(3, 3, 0), verified.Version);
            Assert.AreEqual("ScreenRecorder_Setup_v3.3.0.exe", verified.File);
            Assert.AreEqual(UpdateVerifier.InstallerFileName(verified.Version), verified.File);
            Assert.AreEqual(Installer.Length, verified.Size);
            Assert.AreEqual(64, verified.Sha256.Length);

            using var file = new MemoryStream(Installer);
            UpdateVerifier.VerifyFile(file, verified);
        }

        [TestMethod]
        public void TheSignatureMayCarryStrayWhitespaceOrAByteOrderMark()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);

            UpdateVerifier.Verify(manifest, "\uFEFF" + key.Sign(manifest) + "\r\n", key.Trusted);
        }

        [TestMethod]
        public void WithoutManifestOrSignature_NothingIsTrusted()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);

            Assert.AreEqual(UpdateFailure.MissingSignature, FailureOf(() => UpdateVerifier.Verify(manifest, null, key.Trusted)));
            Assert.AreEqual(UpdateFailure.MissingSignature, FailureOf(() => UpdateVerifier.Verify(manifest, "  ", key.Trusted)));
            Assert.AreEqual(UpdateFailure.MissingSignature, FailureOf(() => UpdateVerifier.Verify(null, key.Sign(manifest), key.Trusted)));
            Assert.AreEqual(UpdateFailure.MissingSignature, FailureOf(() => UpdateVerifier.Verify(Array.Empty<byte>(), key.Sign(manifest), key.Trusted)));
        }

        [TestMethod]
        public void ASignatureByAnotherKey_IsRefused()
        {
            using var key = new TestSigningKey();
            using var stranger = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);

            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, stranger.Sign(manifest), key.Trusted)));
        }

        [TestMethod]
        public void AManifestChangedAfterSigning_IsRefused()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);
            string signature = key.Sign(manifest);

            // The attacker's installer, described by an edited manifest under the old signature.
            byte[] edited = TestSigningKey.Manifest("3.3.0", Encoding.ASCII.GetBytes("MZ something else entirely"));

            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(edited, signature, key.Trusted)));
        }

        [TestMethod]
        public void GarbageForASignatureOrAKey_IsRefused_NotAnError()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);

            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, "not base64!", key.Trusted)));
            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, Convert.ToBase64String(new byte[64]), key.Trusted)));
            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, Convert.ToBase64String(new byte[7]), key.Trusted)));
            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, key.Sign(manifest), new[] { new byte[] { 1, 2, 3 } })));
        }

        [TestMethod]
        public void WithNoTrustedKey_NothingIsAccepted()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);

            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, key.Sign(manifest), Array.Empty<byte[]>())));
            Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, key.Sign(manifest), null)));
        }

        [TestMethod]
        public void AnyOneOfSeveralTrustedKeys_IsEnough()
        {
            using var old = new TestSigningKey();
            using var current = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);

            // A key is replaced by first shipping a version that knows both.
            byte[][] both = { old.PublicKey, current.PublicKey };
            UpdateVerifier.Verify(manifest, old.Sign(manifest), both);
            UpdateVerifier.Verify(manifest, current.Sign(manifest), both);
        }

        [TestMethod]
        public void AProperlySignedManifestOfAnotherApp_IsRefused()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer, app: "kimhwan.SomethingElse");

            Assert.AreEqual(UpdateFailure.WrongContent, FailureOf(() => UpdateVerifier.Verify(manifest, key.Sign(manifest), key.Trusted)));
        }

        [TestMethod]
        [DataRow("ScreenRecorder_Setup_v3.3.1.exe", DisplayName = "another version's installer")]
        [DataRow("..\\..\\ScreenRecorder_Setup_v3.3.0.exe", DisplayName = "a path")]
        [DataRow("ScreenRecorder_Setup_v3.3.0.exe.bat", DisplayName = "another extension")]
        [DataRow("ScreenRecorder_v3.3.0_Portable.zip", DisplayName = "not the installer")]
        [DataRow("setup.exe", DisplayName = "any other name")]
        [DataRow("", DisplayName = "no name")]
        public void AManifestNamingAnUnexpectedFile_IsRefused(string file)
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer, file: file.Replace("\\", "\\\\"));

            Assert.AreEqual(UpdateFailure.WrongContent, FailureOf(() => UpdateVerifier.Verify(manifest, key.Sign(manifest), key.Trusted)));
        }

        [TestMethod]
        [DataRow("{\"app\":\"kimhwan.ScreenRecorder\",\"version\":\"3.3\",\"file\":\"ScreenRecorder_Setup_v3.3.exe\",\"size\":5,\"sha256\":\"HASH\"}", DisplayName = "two-part version")]
        [DataRow("{\"app\":\"kimhwan.ScreenRecorder\",\"version\":\"3.3.0.1\",\"file\":\"ScreenRecorder_Setup_v3.3.0.exe\",\"size\":5,\"sha256\":\"HASH\"}", DisplayName = "four-part version")]
        [DataRow("{\"app\":\"kimhwan.ScreenRecorder\",\"version\":\"3.3.0\",\"file\":\"ScreenRecorder_Setup_v3.3.0.exe\",\"size\":0,\"sha256\":\"HASH\"}", DisplayName = "no size")]
        [DataRow("{\"app\":\"kimhwan.ScreenRecorder\",\"version\":\"3.3.0\",\"file\":\"ScreenRecorder_Setup_v3.3.0.exe\",\"size\":5,\"sha256\":\"abc\"}", DisplayName = "short hash")]
        [DataRow("{\"app\":\"kimhwan.ScreenRecorder\",\"version\":\"3.3.0\",\"file\":\"ScreenRecorder_Setup_v3.3.0.exe\",\"size\":5}", DisplayName = "no hash")]
        [DataRow("{\"app\":\"kimhwan.ScreenRecorder\",\"version\":3,\"file\":\"ScreenRecorder_Setup_v3.3.0.exe\",\"size\":5,\"sha256\":\"HASH\"}", DisplayName = "version not text")]
        [DataRow("[1,2,3]", DisplayName = "not an object")]
        [DataRow("this is not json", DisplayName = "not JSON")]
        public void ASignedManifestThatIsNotAManifest_IsRefused(string json)
        {
            using var key = new TestSigningKey();
            byte[] manifest = Encoding.UTF8.GetBytes(json.Replace("HASH", new string('a', 64)));

            Assert.AreEqual(UpdateFailure.WrongContent, FailureOf(() => UpdateVerifier.Verify(manifest, key.Sign(manifest), key.Trusted)));
        }

        [TestMethod]
        public void AnInstallerThatIsNotTheOneDescribed_IsRefused()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);
            UpdateManifest verified = UpdateVerifier.Verify(manifest, key.Sign(manifest), key.Trusted);

            byte[] sameSize = (byte[])Installer.Clone();
            sameSize[5] ^= 0x01;
            using (var file = new MemoryStream(sameSize))
                Assert.AreEqual(UpdateFailure.FileMismatch, FailureOf(() => UpdateVerifier.VerifyFile(file, verified)));

            using (var file = new MemoryStream(Installer.Concat(new byte[] { 0 }).ToArray()))
                Assert.AreEqual(UpdateFailure.FileMismatch, FailureOf(() => UpdateVerifier.VerifyFile(file, verified)));

            using (var file = new MemoryStream(Installer.Take(Installer.Length - 1).ToArray()))
                Assert.AreEqual(UpdateFailure.FileMismatch, FailureOf(() => UpdateVerifier.VerifyFile(file, verified)));
        }

        [TestMethod]
        public void VerifyFile_ReadsFromTheStart_WhereverTheStreamStood()
        {
            using var key = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);
            UpdateManifest verified = UpdateVerifier.Verify(manifest, key.Sign(manifest), key.Trusted);

            using var file = new MemoryStream(Installer);
            file.Position = file.Length;
            UpdateVerifier.VerifyFile(file, verified);
        }

        [TestMethod]
        public void ParseKey_ReadsAKeyFile_SkippingCommentsAndPemLines()
        {
            using var key = new TestSigningKey();
            string base64 = Convert.ToBase64String(key.PublicKey);

            CollectionAssert.AreEqual(key.PublicKey, UpdateVerifier.ParseKey("# a comment\r\n# another\r\n" + base64 + "\r\n"));
            CollectionAssert.AreEqual(key.PublicKey, UpdateVerifier.ParseKey(
                "-----BEGIN PUBLIC KEY-----\n" + base64.Substring(0, 40) + "\n" + base64.Substring(40) + "\n-----END PUBLIC KEY-----\n"));
            CollectionAssert.AreEqual(key.PublicKey, UpdateVerifier.ParseKey("\uFEFF" + base64));

            Assert.IsNull(UpdateVerifier.ParseKey("# only a comment"));
            Assert.IsNull(UpdateVerifier.ParseKey("not base64 !!"));
            Assert.IsNull(UpdateVerifier.ParseKey(string.Empty));
            Assert.IsNull(UpdateVerifier.ParseKey(null));
        }

        /// <summary>
        /// The keys in the repository are what a release build contains. Each must be a usable
        /// P-256 public key (a damaged file would silently leave the app unable to update),
        /// and none of them accepts a signature made with some other key.
        /// </summary>
        [TestMethod]
        public void TheKeysInTheRepository_AreUsablePublicKeys_AndAreWhatTheAppIsBuiltWith()
        {
            string folder = Path.Combine(RepositoryPaths.Root, "Installers", "update-keys");
            string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.pub") : Array.Empty<string>();

            Assert.AreEqual(files.Length, UpdateVerifier.TrustedKeys.Count, "every key file in the repository is built into the app");

            using var stranger = new TestSigningKey();
            byte[] manifest = TestSigningKey.Manifest("3.3.0", Installer);
            foreach (string file in files)
            {
                byte[] key = UpdateVerifier.ParseKey(File.ReadAllText(file));
                Assert.IsNotNull(key, Path.GetFileName(file) + " is not a key file");
                Assert.IsTrue(UpdateVerifier.TrustedKeys.Any(k => k.SequenceEqual(key)), Path.GetFileName(file) + " is not built in");

                using ECDsa ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(key, out _);
                Assert.AreEqual(256, ecdsa.KeySize, Path.GetFileName(file));
                Assert.AreEqual(UpdateFailure.BadSignature, FailureOf(() => UpdateVerifier.Verify(manifest, stranger.Sign(manifest), new[] { key })));
            }

            Assert.AreEqual(files.Length, files.Select(f => Convert.ToBase64String(UpdateVerifier.ParseKey(File.ReadAllText(f)))).Distinct().Count(), "the keys differ");
        }

        #region The release script and the app agree

        /// <summary>
        /// Runs the script the release workflow signs with (Installers\sign-update.ps1) on a
        /// throw-away key and checks that the app accepts what it produced — the two are
        /// written in different languages against different crypto APIs and must agree on the
        /// manifest's bytes and on the signature's format.
        /// </summary>
        [TestMethod, Timeout(120_000)]
        public void WhatTheReleaseScriptSigns_TheAppAccepts()
        {
            string script = Path.Combine(RepositoryPaths.Root, "Installers", "sign-update.ps1");
            using var temp = new TempDirectory();
            string keys = Directory.CreateDirectory(temp.File("keys")).FullName;
            string installer = temp.File("ScreenRecorder_Setup_v3.3.0.exe");
            File.WriteAllBytes(installer, Installer);

            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(Path.Combine(keys, "test.pub"), "# test key\r\n" + Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) + "\r\n");

            (int exit, string output) = RunSignScript(script, installer, keys, Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
            Assert.AreEqual(0, exit, output);

            byte[] manifest = File.ReadAllBytes(temp.File("update.json"));
            string signature = File.ReadAllText(temp.File("update.json.sig"));
            UpdateManifest verified = UpdateVerifier.Verify(manifest, signature, new[] { key.ExportSubjectPublicKeyInfo() });

            Assert.AreEqual(new Version(3, 3, 0), verified.Version);
            Assert.AreEqual("ScreenRecorder_Setup_v3.3.0.exe", verified.File);
            using (FileStream file = File.OpenRead(installer))
                UpdateVerifier.VerifyFile(file, verified);
        }

        [TestMethod, Timeout(120_000)]
        public void TheReleaseScript_RefusesToSign_WithoutAKey_OrWithOneTheAppDoesNotKnow()
        {
            string script = Path.Combine(RepositoryPaths.Root, "Installers", "sign-update.ps1");
            using var temp = new TempDirectory();
            string keys = Directory.CreateDirectory(temp.File("keys")).FullName;
            string installer = temp.File("ScreenRecorder_Setup_v3.3.0.exe");
            File.WriteAllBytes(installer, Installer);

            using ECDsa known = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(Path.Combine(keys, "test.pub"), Convert.ToBase64String(known.ExportSubjectPublicKeyInfo()));

            (int exit, string output) = RunSignScript(script, installer, keys, privateKey: null);
            Assert.AreNotEqual(0, exit, "no key: " + output);

            (exit, output) = RunSignScript(script, installer, keys, Convert.ToBase64String(other.ExportPkcs8PrivateKey()));
            Assert.AreNotEqual(0, exit, "a key the app does not know: " + output);

            Assert.IsFalse(File.Exists(temp.File("update.json")), "nothing is written when signing is refused");
            Assert.IsFalse(File.Exists(temp.File("update.json.sig")));
        }

        private static (int ExitCode, string Output) RunSignScript(string script, string installer, string keysFolder, string privateKey)
        {
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string argument in new[]
                     {
                         "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                         "-Installer", installer, "-Version", "3.3.0", "-KeysDir", keysFolder, "-KeyVariable", "TEST_UPDATE_SIGNING_KEY",
                     })
            {
                start.ArgumentList.Add(argument);
            }

            if (privateKey != null)
                start.Environment["TEST_UPDATE_SIGNING_KEY"] = privateKey;
            else
                start.Environment.Remove("TEST_UPDATE_SIGNING_KEY");

            using Process process = Process.Start(start);
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output);
        }

        #endregion
    }
}
