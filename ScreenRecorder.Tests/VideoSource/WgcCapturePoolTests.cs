using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.VideoSource;
using Windows.Graphics;

namespace ScreenRecorder.Tests.VideoSource
{
    /// <summary>
    /// How large the capture buffers are. Rebuilding them while a window is resized loses
    /// frames, and asking for more than Direct3D can create ends the capture.
    /// </summary>
    [TestClass]
    public sealed class WgcCapturePoolTests
    {
        private static (int, int) Size(int currentW, int currentH, int contentW, int contentH)
        {
            SizeInt32 size = WgcCapture.PoolSizeFor(
                new SizeInt32 { Width = currentW, Height = currentH }, new SizeInt32 { Width = contentW, Height = contentH });
            return (size.Width, size.Height);
        }

        [TestMethod]
        public void NoRoomAsked_IsTheItemsSize() => Assert.AreEqual((800, 600), Size(0, 0, 800, 600));

        [TestMethod]
        public void ContentThatFits_KeepsTheBuffers()
        {
            Assert.AreEqual((1920, 1080), Size(1920, 1080, 800, 600));
            Assert.AreEqual((1920, 1080), Size(1920, 1080, 1920, 1080));
        }

        [TestMethod]
        public void LargerContent_GrowsOnlyTheSideThatIsTooSmall()
            => Assert.AreEqual((2500, 1080), Size(1920, 1080, 2500, 700));

        [TestMethod]
        public void NeverLargerThanATextureCanBe()
        {
            Assert.AreEqual((WgcCapture.MaxTextureSize, 1080), Size(1920, 1080, 20_000, 1000));

            // At the limit already: the same size again, so the buffers are not rebuilt per frame.
            Assert.AreEqual((WgcCapture.MaxTextureSize, 1080), Size(WgcCapture.MaxTextureSize, 1080, 20_000, 1000));
        }
    }
}
