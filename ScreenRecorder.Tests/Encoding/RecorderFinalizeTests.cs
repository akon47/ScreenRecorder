using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.Encoder;
using ScreenRecorder.Tests.Support;

namespace ScreenRecorder.Tests.Encoding
{
    /// <summary>The disk fills up, or the network share goes away, just when the recording is being finished.</summary>
    [TestClass]
    [TestCategory("Integration")]
    public sealed class RecorderFinalizeTests : RecorderTestBase
    {
        [TestMethod, Timeout(60_000)]
        [DataRow("mp4", "mp4")]
        [DataRow("matroska", "mkv")]
        public void Stop_FileCannotBeFinished_IsNotASuccess_AndSaysWhy(string format, string extension)
        {
            string path = PathFor("full." + extension);
            using var recorder = new Recorder(path, format, SoftwareVideo(30), null);
            recorder.Start();
            for (int i = 0; i < 30; i++)
                RecorderFeed.SubmitPattern(recorder, Width, Height, i, i);
            RecorderFeed.WaitForVideoEncoded(recorder);

            using (var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                other.Lock(0, long.MaxValue / 2); // every further write fails
                recorder.Stop();
            }

            Assert.IsFalse(recorder.CompletedSuccessfully);
            Assert.IsNotNull(recorder.Fault, "nothing says why");
        }
    }
}
