using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Controls;
using ScreenRecorder.Region;
using ScreenRecorder.Shortcut;
using ScreenRecorder.Theming;
using ScreenRecorder.Views;

namespace ScreenRecorder.AppTests.Views
{
    /// <summary>Rules of the picker, the menus and the look that need no window on screen.</summary>
    [TestClass]
    public sealed class SmallFixesTests
    {
        private static readonly Rect[] Monitors = { new Rect(0, 0, 1920, 1080), new Rect(1920, 0, 1280, 720) };

        [TestMethod]
        [DataRow(1000, 500, 1000, 500)]
        [DataRow(3199, 719, 3200, 720)]   // the last pixel the pointer can reach
        [DataRow(500, 1079, 500, 1080)]
        [DataRow(1919, 300, 1920, 300)]   // up to the seam
        [DataRow(1920, 300, 1920, 300)]
        [DataRow(3000, 900, 3000, 900)]   // on no monitor
        public void DraggedToTheEdge_ReachesIt(double x, double y, double expectedX, double expectedY)
            => Assert.AreEqual(new Point(expectedX, expectedY), RegionSelectorSession.ToCorner(new Point(x, y), Monitors));

        [TestMethod]
        public void LongWindowTitle_IsNotCutThroughAnEmoji()
        {
            for (int at = 50; at < 62; at++)
            {
                string title = WindowList.ShortenTitle(new string('a', at) + "\U0001F600" + new string('b', 40));

                Assert.IsTrue(title.Length <= WindowList.MaximumTitleLength);
                for (int i = 0; i < title.Length; i++)
                {
                    if (char.IsHighSurrogate(title[i]))
                        Assert.IsTrue(i + 1 < title.Length && char.IsLowSurrogate(title[++i]), "cut at " + at);
                }
            }
        }

        [TestMethod]
        public void NumberPadPoint_IsShownAsAPoint()
            => Assert.AreEqual("Ctrl+.", KeyGestureFormatter.Format(Key.Decimal, ModifierKeys.Control));

        [TestMethod]
        public void BorderOfAWaitingDisplay_LiesOnThatDisplay()
        {
            Rect display = Monitors[1];
            Rect inside = RecordingFrameWindow.InsideOf(display);

            Assert.IsTrue(display.Contains(Rect.Inflate(inside, 8, 8)), "2 units wide at 400 %");
        }

        [TestMethod]
        public void KoreanTooltip_BreaksBetweenWordsOnly()
        {
            StaRunner.Run(() =>
            {
                const string text = "녹화 버튼을 누르면 선택한 영역을 바로 녹화하지 않고 표시만 해 둡니다. 준비가 끝나면 시작하세요.";
                var resources = new ResourceDictionary();
                foreach (string file in new[] { "Themes/Tokens.Dark.xaml", "Icons.xaml", "Themes/Controls.xaml" })
                    resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ScreenRecorder;component/" + file) });
                var tip = new ToolTip { Resources = resources, Content = text, Style = (Style)resources[typeof(ToolTip)] };

                tip.ApplyTemplate();
                tip.Measure(new Size(320, double.PositiveInfinity));
                tip.Arrange(new Rect(tip.DesiredSize));

                WordWrapText wrapped = Descendants(tip).OfType<WordWrapText>().Single();
                string shown = Descendants(wrapped).OfType<TextBlock>().Single().Text;
                Assert.IsTrue(shown.Contains('\n'), "control: it does not fit on one line");
                CollectionAssert.AreEqual(text.Split(' '), shown.Split(' ', '\n'));
            });
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (DependencyObject below in Descendants(child))
                    yield return below;
            }
        }

        [TestMethod]
        public void HighContrast_PointedAtItemsAndTheMeter_CanBeTold()
        {
            StaRunner.Run(() =>
            {
                var tokens = new ResourceDictionary { Source = ThemeManager.TokensUri(AppTheme.HighContrast) };
                var host = new Border { Resources = tokens };
                Color Token(string key)
                {
                    host.SetResourceReference(Border.BackgroundProperty, key);
                    return ((SolidColorBrush)host.Background).Color;
                }

                Assert.AreEqual(SystemColors.HighlightColor, Token("HighlightStrokeColorBrush"));
                Assert.AreNotEqual(Token("SystemFillColorCautionBrush"), Token("MeterTrackColorBrush"), "the warning would look like the empty meter");
            });
        }

    }
}
