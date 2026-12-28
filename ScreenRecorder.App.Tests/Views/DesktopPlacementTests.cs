using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Region;
using ScreenRecorder.Theming;

namespace ScreenRecorder.AppTests.Views
{
    [TestClass]
    public sealed class DesktopPlacementTests
    {
        private static readonly Rect Main = new Rect(0, 0, 2560, 1440);
        private static readonly Rect LeftOfMain = new Rect(-1920, 200, 1920, 1080);

        [TestMethod]
        public void KeepVisible_LeavesAWindowOnAMonitorLeftOfThePrimaryAlone()
        {
            var window = new Rect(-1500, 300, 360, 108);
            Assert.AreEqual(window, DesktopPlacement.KeepVisible(window, new[] { Main, LeftOfMain }));
        }

        [TestMethod]
        public void KeepVisible_LeavesAWindowAcrossTwoMonitorsAlone()
        {
            var window = new Rect(-100, 300, 360, 108);
            Assert.AreEqual(window, DesktopPlacement.KeepVisible(window, new[] { Main, LeftOfMain }));
        }

        [TestMethod]
        public void KeepVisible_BringsAWindowBackFromADisplayThatIsGone()
        {
            Rect moved = DesktopPlacement.KeepVisible(new Rect(-1500, 300, 360, 108), new[] { Main });
            Assert.AreEqual(new Rect(0, 300, 360, 108), moved);
        }

        [TestMethod]
        public void KeepVisible_GoesToTheNearestDisplay_WhenItTouchesNone()
        {
            Rect moved = DesktopPlacement.KeepVisible(new Rect(-3000, 5000, 360, 108), new[] { Main, LeftOfMain });
            Assert.AreEqual(new Rect(-1920, 1172, 360, 108), moved);
        }

        [TestMethod]
        public void KeepVisible_PullsInAWindowThatIsPartlyOutside()
        {
            Rect moved = DesktopPlacement.KeepVisible(new Rect(2400, 1400, 360, 108), new[] { Main });
            Assert.AreEqual(new Rect(2200, 1332, 360, 108), moved);
        }

        [TestMethod]
        public void PlaceBelow_OpensUnderTheAnchor_AndAboveWhenThereIsNoRoom()
        {
            var workArea = new Rect(0, 0, 1920, 1032);
            var size = new Size(430, 376);

            Assert.AreEqual(new Rect(100, 178, 430, 376), DesktopPlacement.PlaceBelow(new Rect(100, 100, 240, 72), size, 6, workArea));
            Assert.AreEqual(new Rect(100, 518, 430, 376), DesktopPlacement.PlaceBelow(new Rect(100, 900, 240, 72), size, 6, workArea));
        }

        [TestMethod]
        public void PlaceBelow_StaysInsideTheWorkArea()
        {
            var workArea = new Rect(0, 0, 1920, 1032);

            // At the right edge, and too tall for either side of the anchor.
            Assert.AreEqual(1490, DesktopPlacement.PlaceBelow(new Rect(1680, 24, 240, 72), new Size(430, 376), 6, workArea).X);
            Assert.AreEqual(132, DesktopPlacement.PlaceBelow(new Rect(100, 500, 240, 72), new Size(430, 900), 6, workArea).Y);
            Assert.AreEqual(0, DesktopPlacement.PlaceBelow(new Rect(100, 500, 240, 72), new Size(430, 1200), 6, workArea).Y);
        }

        [TestMethod]
        public void TheApp_IsPerMonitorDpiAware()
        {
            // Without it Windows stretches the windows on a scaled display and all text is blurred.
            string manifest = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "app.manifest"));
            StringAssert.Contains(manifest, ">PerMonitorV2</dpiAwareness>");
            Assert.IsFalse(Attribute.IsDefined(typeof(DesktopPlacement).Assembly, typeof(DisableDpiAwarenessAttribute)));
        }

        [DataTestMethod]
        [DataRow(1.0, TextFormattingMode.Display)]
        [DataRow(1.25, TextFormattingMode.Ideal)]
        [DataRow(1.5, TextFormattingMode.Ideal)]
        [DataRow(2.0, TextFormattingMode.Ideal)]
        public void Text_IsFittedToThePixelsOnlyAtFullSize(double scale, TextFormattingMode expected)
            => Assert.AreEqual(expected, TextClarity.ModeFor(scale));

        [DataTestMethod]
        [DataRow(1.0)]
        [DataRow(1.25)]
        [DataRow(1.5)]
        [DataRow(1.75)]
        [DataRow(2.25)]
        public void Picker_MapsBetweenItsOwnUnitsAndDesktopPixelsWithoutLosingOne(double scale)
        {
            var origin = new Point(-1920, 200);
            for (int pixel = 0; pixel < 500; pixel++)
            {
                var desktop = new Rect(origin.X + pixel, origin.Y + pixel * 2, 640 + pixel, 360);
                Rect local = RegionSelector.ToLocal(desktop, origin, scale);

                Assert.AreEqual(desktop.TopLeft, RegionSelector.ToDesktop(local.TopLeft, origin, scale));
                Assert.AreEqual(desktop.BottomRight, RegionSelector.ToDesktop(local.BottomRight, origin, scale));
            }
        }

        [TestMethod]
        public void Picker_CanDrawWithTheSystemColorsOfHighContrast()
        {
            StaRunner.Run(() =>
            {
                ResourceDictionary tokens = StaRunner.LoadDictionary("Themes/Tokens.HighContrast.xaml");
                Assert.IsTrue(RegionSelector.CreateFrozenPen((Brush)tokens["AccentFillColorDefaultBrush"], 2).IsFrozen);

                var following = new SolidColorBrush();
                System.Windows.Data.BindingOperations.SetBinding(following, SolidColorBrush.ColorProperty,
                    new System.Windows.Data.Binding { Source = Colors.Red });
                Assert.IsFalse(following.CanFreeze, "the case this is about");
                Pen pen = RegionSelector.CreateFrozenPen(following, 2);
                Assert.IsTrue(pen.IsFrozen);
                Assert.AreEqual(Colors.Red, ((SolidColorBrush)pen.Brush).Color);
            });
        }
    }
}
