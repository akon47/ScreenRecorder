using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Controls;

namespace ScreenRecorder.AppTests.Controls
{
    [TestClass]
    public sealed class WordWrapTextTests
    {
        // One unit per character.
        private static string Wrap(string text, double width) => WordWrapText.Wrap(text, width, line => line.Length);

        [DataTestMethod]
        [DataRow("가나 다라 마바", 5, "가나 다라\n마바")]
        [DataRow("가나 다라 마바", 4, "가나\n다라\n마바")]
        [DataRow("가나 다라", 100, "가나 다라")]
        [DataRow("가나\n다라 마바", 5, "가나\n다라 마바")]
        [DataRow("가나\r\n\r\n다라", 5, "가나\n\n다라")]
        [DataRow("아주긴낱말하나 끝", 4, "아주긴낱\n말하나\n끝")]
        [DataRow("", 5, "")]
        public void Wrap_BreaksBetweenWords(string text, double width, string expected)
            => Assert.AreEqual(expected, Wrap(text, width));

        [TestMethod]
        public void Wrap_WithoutALimit_ChangesNothing()
            => Assert.AreEqual("가나 다라", Wrap("가나 다라", double.PositiveInfinity));

        [TestMethod]
        public void OnlyKorean_IsWrappedHere()
        {
            Assert.IsTrue(WordWrapText.ContainsKorean("Save 저장"));
            Assert.IsFalse(WordWrapText.ContainsKorean("Recording path does not exist"));
            Assert.IsFalse(WordWrapText.ContainsKorean("録画の保存先"));
        }

        [TestMethod]
        public void Element_GrowsWithItsLines()
        {
            StaRunner.Run(() =>
            {
                var text = new WordWrapText { Text = "입력란을 클릭한 뒤 키를 누르세요" };
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double oneLine = text.DesiredSize.Height;

                text.Measure(new Size(80, double.PositiveInfinity));
                Assert.IsTrue(text.DesiredSize.Height >= oneLine * 2);
                Assert.IsTrue(text.DesiredSize.Width <= 80);
            });
        }
    }
}
