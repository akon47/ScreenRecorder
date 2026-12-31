using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Services;
using ScreenRecorder.Theming;
using ScreenRecorder.Views;

namespace ScreenRecorder.AppTests.Views
{
    /// <summary>
    /// Windows really shown (far off-screen where possible, never activated). Tooltips and
    /// menus always open on the screen, so these need an interactive desktop.
    /// </summary>
    [TestClass]
    [TestCategory("Hardware")]
    public sealed class CaptureExclusionTests
    {
        // Nothing here is about drawing: leave the graphics card out of it.
        [ClassInitialize]
        public static void DrawInSoftware(TestContext context)
            => RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        private static Window OffScreenWindow() => new Window
        {
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            Left = -30000, Top = -30000, Width = 60, Height = 40, Content = new Button(),
        };

        private static IntPtr HandleOf(Visual visual) => ((HwndSource)PresentationSource.FromVisual(visual)).Handle;

        [TestMethod]
        public void TooltipsMenusAndSubmenus_AreHidden_WhileRecording_AndOnlyThen()
        {
            StaRunner.Run(() =>
            {
                using var exclusion = new CaptureExclusionService();
                Window window = OffScreenWindow();
                window.Show();

                var tip = new ToolTip { Content = "tip", PlacementTarget = window };
                exclusion.SetActive(true);
                tip.IsOpen = true;
                StaRunner.PumpUntilIdle();
                Assert.IsTrue(CaptureExclusionService.IsExcluded(HandleOf(tip)), "tooltip");
                exclusion.SetActive(false);
                Assert.IsFalse(CaptureExclusionService.IsExcluded(HandleOf(tip)), "tooltip after the recording");
                tip.IsOpen = false;

                var entry = new MenuItem { Header = "entry" };
                var parent = new MenuItem { Header = "parent", Items = { entry } };
                var menu = new ContextMenu { Items = { parent }, PlacementTarget = window };
                menu.IsOpen = true;
                StaRunner.PumpUntilIdle();
                Assert.IsFalse(CaptureExclusionService.IsExcluded(HandleOf(menu)), "menu while idle");
                exclusion.SetActive(true); // a shortcut starts the recording while the menu is open
                Assert.IsTrue(CaptureExclusionService.IsExcluded(HandleOf(menu)), "menu that was open already");
                parent.IsSubmenuOpen = true;
                StaRunner.PumpUntilIdle();
                Assert.IsTrue(CaptureExclusionService.IsExcluded(HandleOf(entry)), "submenu");
                menu.IsOpen = false;
                window.Close();
            });
        }

        [TestMethod]
        public void WindowHiddenDuringTheRecording_IsVisibleToCaptureAgainAfterwards()
        {
            StaRunner.Run(() =>
            {
                using var exclusion = new CaptureExclusionService();
                Window window = OffScreenWindow();
                exclusion.Register(window);
                window.Show();
                exclusion.SetActive(true);
                Assert.IsTrue(CaptureExclusionService.IsExcluded(HandleOf(window)));

                window.Hide();
                exclusion.SetActive(false);
                window.Show();

                Assert.IsFalse(CaptureExclusionService.IsExcluded(HandleOf(window)));
                window.Close();
            });
        }

        [TestMethod]
        public void ClickRing_IsAboveATopmostWindowThatCameLater()
        {
            StaRunner.Run(() =>
            {
                var ring = new ClickRingWindow();
                ring.Play(new Point(-30000, -30000), rightButton: false);
                Window menu = OffScreenWindow();
                menu.Show();
                NativeMethods.SetWindowPos(HandleOf(menu), NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                Assert.IsTrue(IsAbove(HandleOf(menu), HandleOf(ring)), "control: the later window covers the ring");

                ring.Play(new Point(-30000, -30000), rightButton: true);

                Assert.IsTrue(IsAbove(HandleOf(ring), HandleOf(menu)));
                menu.Close();
                ring.Close();
            });
        }

        private static bool IsAbove(IntPtr upper, IntPtr lower)
        {
            const uint next = 2; // GW_HWNDNEXT: the window below
            for (IntPtr hwnd = GetWindow(upper, next); hwnd != IntPtr.Zero; hwnd = GetWindow(hwnd, next))
            {
                if (hwnd == lower)
                    return true;
            }

            return false;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    }
}
