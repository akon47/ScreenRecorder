using System;
using System.Diagnostics;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;

namespace ScreenRecorder.AppTests.Services
{
    /// <summary>
    /// Installed copies accept only the keys they were built with, so the script that creates
    /// keys must not put a new one in the place of the one in use.
    /// </summary>
    [TestClass]
    public sealed class UpdateKeyScriptTests
    {
        [TestMethod, Timeout(60_000)]
        public void NewKey_NextToAnExistingOne_IsRefused_BeforeAnythingIsCreated()
        {
            using var temp = new TempDirectory();
            string script = temp.File("new-update-key.ps1");
            File.Copy(Path.Combine(RepositoryPaths.Root, "Installers", "new-update-key.ps1"), script);
            string keys = Directory.CreateDirectory(temp.File("update-keys")).FullName;
            File.WriteAllText(Path.Combine(keys, "2020.pub"), "# the key in use");

            // A stand-in for the GitHub CLI, and a PATH on which the real one cannot be found.
            string tools = Directory.CreateDirectory(temp.File("tools")).FullName;
            File.WriteAllText(Path.Combine(tools, "gh.cmd"), "@exit /b 1");
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var start = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"),
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -Name 2021 -Repository nobody/nothing")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = temp.Path,
            };
            start.Environment["PATH"] = tools + ";" + system;
            start.Environment.Remove("PSModulePath"); // a newer PowerShell's modules do not load in this one

            using Process process = Process.Start(start);
            var output = process.StandardOutput.ReadToEndAsync();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            Assert.AreNotEqual(0, process.ExitCode, output.Result);
            StringAssert.Contains(error.Replace("\r", "").Replace("\n", ""), "UPDATE_SIGNING_KEY_2021");
            Assert.AreEqual(1, Directory.GetFiles(keys).Length, "a public key was written");
        }
    }
}
