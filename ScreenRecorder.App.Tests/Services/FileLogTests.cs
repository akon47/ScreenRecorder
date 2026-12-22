using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.Services;

namespace ScreenRecorder.AppTests.Services
{
    [TestClass]
    public sealed class FileLogTests
    {
        private string _folder;

        [TestInitialize]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "ScreenRecorder.LogTests." + Guid.NewGuid().ToString("N"));
        }

        [TestCleanup]
        public void TearDown()
        {
            try { Directory.Delete(_folder, recursive: true); } catch { }
        }

        private static readonly DateTime Noon = new DateTime(2026, 3, 4, 12, 0, 0, 5);

        [TestMethod]
        public void Write_CreatesTheFolderAndAppendsOneTimestampedLinePerNote()
        {
            var log = new FileLog(_folder, now: () => Noon);

            log.Write("first");
            log.Write("second");

            string[] lines = File.ReadAllLines(log.FilePath);
            CollectionAssert.AreEqual(
                new[] { "2026-03-04 12:00:00.005  first", "2026-03-04 12:00:00.005  second" }, lines);
            Assert.AreEqual(Path.Combine(_folder, FileLog.FileName), log.FilePath);
        }

        [TestMethod]
        public void Write_WithAnError_AddsItsTypeAndMessage_AndTheInnermostCause()
        {
            var log = new FileLog(_folder, now: () => Noon);
            var cause = new UnauthorizedAccessException("microphone access is off");
            var error = new InvalidOperationException("could not start", new IOException("device", cause));

            log.Write("microphone: could not be started", error);
            log.Write("plain", new FormatException("bad"));

            string[] lines = File.ReadAllLines(log.FilePath);
            Assert.AreEqual(
                "2026-03-04 12:00:00.005  microphone: could not be started  | InvalidOperationException: could not start" +
                "  <- UnauthorizedAccessException: microphone access is off", lines[0]);
            Assert.AreEqual("2026-03-04 12:00:00.005  plain  | FormatException: bad", lines[1]);
        }

        [TestMethod]
        public void Write_KeepsEveryNoteOnOneLine()
        {
            var log = new FileLog(_folder, now: () => Noon);

            log.Write("two\r\nlines", new Exception("and\nmore"));
            log.Write(null);

            string[] lines = File.ReadAllLines(log.FilePath);
            Assert.AreEqual(2, lines.Length);
            Assert.AreEqual("2026-03-04 12:00:00.005  two  lines  | Exception: and more", lines[0]);
            Assert.AreEqual("2026-03-04 12:00:00.005", lines[1].TrimEnd());
        }

        [TestMethod]
        public void Write_LeavesTheUsersFolderOut()
        {
            var log = new FileLog(_folder, now: () => Noon, homeFolder: @"C:\Users\Jane Doe\");

            log.Write(@"saved to C:\Users\Jane Doe\Videos\a.mp4", new IOException(@"avio_open2 failed for 'c:\users\jane doe\Videos\a.mp4'"));
            log.Write(@"elsewhere: D:\Recordings\b.mp4");

            string text = File.ReadAllText(log.FilePath);
            Assert.IsFalse(text.Contains("Jane", StringComparison.OrdinalIgnoreCase), text);
            StringAssert.Contains(text, @"saved to ~\Videos\a.mp4");
            StringAssert.Contains(text, @"failed for '~\Videos\a.mp4'");
            StringAssert.Contains(text, @"D:\Recordings\b.mp4");
        }

        [TestMethod]
        public void Write_ByDefault_LeavesThisUsersProfileFolderOut()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var log = new FileLog(_folder, now: () => Noon);

            log.Write("opened " + Path.Combine(home, "Videos", "a.mp4"));

            Assert.AreEqual(@"2026-03-04 12:00:00.005  opened ~\Videos\a.mp4", File.ReadAllLines(log.FilePath).Single());
        }

        [TestMethod]
        public void Write_PastTheSizeLimit_SetsTheFileAsideAndStartsANewOne()
        {
            var log = new FileLog(_folder, maxBytes: 200, now: () => Noon);
            string oldPath = Path.Combine(_folder, FileLog.OldFileName);

            for (int i = 0; i < 6; i++)
                log.Write("note " + i + " " + new string('x', 40)); // ~70 bytes each

            // The size is looked at before a note is written: notes 0-2 passed the limit and were
            // set aside when note 3 came.
            Assert.IsTrue(File.Exists(oldPath));
            string[] old = File.ReadAllLines(oldPath);
            string[] current = File.ReadAllLines(log.FilePath);
            Assert.IsTrue(old[0].Contains("note 0"));
            Assert.AreEqual(6, old.Length + current.Length, "no note is lost when the file is set aside");
            Assert.IsTrue(current.Last().Contains("note 5"));

            // The file set aside before is replaced, not kept: at most two files, bounded size.
            for (int i = 6; i < 30; i++)
                log.Write("note " + i + " " + new string('x', 40));

            Assert.AreEqual(2, Directory.GetFiles(_folder).Length);
            Assert.IsTrue(new FileInfo(log.FilePath).Length < 400);
            Assert.IsTrue(new FileInfo(oldPath).Length < 400);
            Assert.IsFalse(File.ReadAllText(oldPath).Contains("note 0 "));
        }

        [TestMethod]
        public void Write_WhenTheFileCannotBeWritten_DoesNotThrow()
        {
            var log = new FileLog(_folder, now: () => Noon);
            log.Write("first");

            using (new FileStream(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
                log.Write("while locked");

            log.Write("after");
            string text = File.ReadAllText(log.FilePath);
            Assert.IsTrue(text.Contains("first") && text.Contains("after"));
            Assert.IsFalse(text.Contains("while locked"));

            // A folder that cannot exist at all.
            new FileLog(Path.Combine(_folder, "a\0b")).Write("nowhere");
            new FileLog(null).Write("no folder given");
        }

        [TestMethod]
        public void Write_FromManyThreads_LosesNothing()
        {
            var log = new FileLog(_folder, now: () => Noon);

            Parallel.For(0, 200, i => log.Write("note " + i));

            string[] lines = File.ReadAllLines(log.FilePath);
            Assert.AreEqual(200, lines.Length);
            Assert.AreEqual(200, lines.Select(l => l.Substring(l.IndexOf("note", StringComparison.Ordinal))).Distinct().Count());
        }
    }
}
