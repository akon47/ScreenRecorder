using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;

namespace ScreenRecorder.Theming
{
    /// <summary>
    /// Puts windows at exact places on the desktop.
    ///
    /// The app is per-monitor DPI aware, so there are two units: desktop coordinates (what
    /// Windows, the recorder and <see cref="System.Windows.Forms.Screen"/> use) are real pixels,
    /// while WPF lays out in units of 1/96 inch and reads <c>Window.Left</c> / <c>Top</c> in the
    /// scale of whichever monitor the window happens to be on. That makes those two properties
    /// ambiguous as soon as two monitors differ in scale, so every window that has to be at a
    /// certain place is placed here, in pixels.
    /// </summary>
    internal static class DesktopPlacement
    {
        /// <summary>Pixels per WPF unit on the monitor the window is on (1.5 at 150 %).</summary>
        public static double GetScale(Window window)
        {
            uint dpi = NativeMethods.GetDpiForWindow(Handle(window));
            return dpi == 0 ? 1.0 : dpi / 96.0;
        }

        /// <summary>The window's rectangle in desktop pixels.</summary>
        public static Rect GetBounds(Window window)
            => NativeMethods.GetWindowRect(Handle(window), out NativeMethods.RECT r)
                ? new Rect(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top))
                : Rect.Empty;

        /// <summary>Moves the window (created if necessary, not shown) without resizing it.</summary>
        public static void MoveTo(Window window, double x, double y)
            => SetPosition(window, new Rect(x, y, 0, 0), NativeMethods.SWP_NOSIZE);

        /// <summary>Gives the window exactly this rectangle, in desktop pixels.</summary>
        public static void SetBounds(Window window, Rect pixels) => SetPosition(window, pixels, 0);

        private static void SetPosition(Window window, Rect pixels, uint flags)
        {
            IntPtr hwnd = Handle(window);

            // Twice: arriving on a monitor with another scale makes Windows resize the window
            // for that scale, which may also shift it. The second call has the last word.
            for (int pass = 0; pass < 2; pass++)
            {
                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(pixels.X), (int)Math.Round(pixels.Y),
                    (int)Math.Round(pixels.Width), (int)Math.Round(pixels.Height),
                    flags | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
        }

        private static IntPtr Handle(Window window) => new WindowInteropHelper(window).EnsureHandle();

        #region Geometry

        /// <summary>
        /// Where a window goes that may have been left on a display that is gone: unchanged while
        /// all of it is visible (it may span monitors), otherwise pulled into the display it
        /// overlaps most, or into the nearest one.
        /// </summary>
        public static Rect KeepVisible(Rect window, IReadOnlyList<Rect> displays)
        {
            if (window.IsEmpty || displays == null || displays.Count == 0)
                return window;

            double visible = 0, best = -1, nearest = double.MaxValue;
            Rect target = displays[0];
            foreach (Rect display in displays)
            {
                Rect shared = Rect.Intersect(window, display);
                double area = shared.IsEmpty ? 0 : shared.Width * shared.Height;
                visible += area;

                double distance = (Center(window) - Center(display)).Length;
                if (area > best || (area == best && distance < nearest))
                {
                    best = area;
                    nearest = distance;
                    target = display;
                }
            }

            return visible >= window.Width * window.Height ? window : MoveInside(window, target);
        }

        /// <summary>
        /// Where a flyout of <paramref name="size"/> opens: under its anchor, above it when there
        /// is no room below, and always inside the work area.
        /// </summary>
        public static Rect PlaceBelow(Rect anchor, Size size, double gap, Rect workArea)
        {
            double top = anchor.Bottom + gap;
            if (top + size.Height > workArea.Bottom)
            {
                double above = anchor.Top - size.Height - gap;
                if (above >= workArea.Top)
                    top = above;
            }

            return MoveInside(new Rect(anchor.Left, top, size.Width, size.Height), workArea);
        }

        /// <summary>Moves a rectangle inside another; the top left corner wins when it is too large.</summary>
        public static Rect MoveInside(Rect window, Rect area)
        {
            double x = Math.Max(area.Left, Math.Min(window.X, area.Right - window.Width));
            double y = Math.Max(area.Top, Math.Min(window.Y, area.Bottom - window.Height));
            return new Rect(x, y, window.Width, window.Height);
        }

        public static Rect ToRect(System.Drawing.Rectangle r) => new Rect(r.X, r.Y, r.Width, r.Height);

        private static Point Center(Rect r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        #endregion
    }
}
