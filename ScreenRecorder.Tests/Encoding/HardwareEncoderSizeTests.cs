using MediaEncoder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.Encoder;

namespace ScreenRecorder.Tests.Encoding
{
    /// <summary>
    /// The rule only. Never try it out on a real encoder: a too narrow picture hangs AMD's
    /// H.265 encoder together with the graphics driver.
    /// </summary>
    [TestClass]
    public sealed class HardwareEncoderSizeTests
    {
        [TestMethod]
        [DataRow(VideoCodec.Hevc, HwAccel.Amf, 128, 720, false)]
        [DataRow(VideoCodec.H265, HwAccel.Amf, 130, 720, false)]
        [DataRow(VideoCodec.Hevc, HwAccel.Amf, 158, 720, false)]
        [DataRow(VideoCodec.Hevc, HwAccel.Amf, 160, 126, false)]
        [DataRow(VideoCodec.Hevc, HwAccel.Amf, 160, 128, true)]
        [DataRow(VideoCodec.Hevc, HwAccel.Amf, 1920, 1080, true)]
        [DataRow(VideoCodec.H264, HwAccel.Amf, 128, 128, true)]
        [DataRow(VideoCodec.Hevc, HwAccel.Nvenc, 128, 128, true)]
        [DataRow(VideoCodec.Hevc, HwAccel.Software, 2, 2, true)]
        public void IsSafeSize(VideoCodec codec, HwAccel backend, int width, int height, bool expected)
            => Assert.AreEqual(expected, HardwareEncoders.IsSafeSize(codec, backend, width, height));
    }
}
