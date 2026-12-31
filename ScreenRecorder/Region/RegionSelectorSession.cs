using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace ScreenRecorder.Region
{
    /// <summary>
    /// Shows one <see cref="RegionSelectorWindow"/> per monitor and coordinates them as a single
    /// modal selection. A single desktop-spanning window cannot cover monitors of different
    /// scales: a window is drawn in the scale of exactly one of them (issue #58 follow-up).
    /// </summary>
    public class RegionSelectorSession
    {
        private readonly List<RegionSelectorWindow> _windows = new List<RegionSelectorWindow>();
        private DispatcherFrame _frame;
        private bool _completed;
        private bool _syncingMode;

        /// <summary>Last active mode, persisted back to config by the caller.</summary>
        public RegionSelectionMode RegionSelectionMode { get; private set; }

        /// <summary>The selection, or null when cancelled.</summary>
        public RegionSelectionResult RegionSelectionResult { get; private set; }

        /// <summary>
        /// The rectangle currently being dragged, in desktop coordinates (Empty when none). A
        /// drag may cross monitors, so the rectangle is shared: every overlay draws the part
        /// of it that lies on its own monitor.
        /// </summary>
        internal Rect Selection { get; private set; } = Rect.Empty;

        /// <summary>Real pixel size the current <see cref="Selection"/> will be recorded at.</summary>
        internal Size SelectionPixelSize { get; private set; }

        /// <summary>Bounding box of all monitors (desktop coordinates).</summary>
        internal Rect DesktopBounds { get; private set; } = Rect.Empty;

        private ScreenRecorder.DirectX.MonitorInfo[] _monitors = System.Array.Empty<ScreenRecorder.DirectX.MonitorInfo>();

        /// <summary>Updates the dragged rectangle and redraws every overlay.</summary>
        internal void SetSelection(Rect desktopRect)
        {
            Selection = desktopRect;

            var layout = desktopRect.IsEmpty ? null : ScreenRecorder.VideoSource.CaptureLayout.ForDesktopRegion(_monitors, desktopRect);
            SelectionPixelSize = layout == null ? default : new Size(layout.Width, layout.Height);

            foreach (var window in _windows)
                window.InvalidateSelection();
        }

        /// <summary>
        /// The lower right corner of a dragged area. The pointer cannot go further than the last
        /// pixel of a monitor, so being on that one means "up to the edge".
        /// </summary>
        internal Point ToCorner(Point last) => ToCorner(last, _monitors.Select(m => m.Bounds));

        internal static Point ToCorner(Point last, IEnumerable<Rect> monitors)
        {
            foreach (Rect monitor in monitors)
            {
                if (last.X < monitor.Left || last.Y < monitor.Top || last.X >= monitor.Right || last.Y >= monitor.Bottom)
                    continue;

                return new Point(last.X >= monitor.Right - 1 ? monitor.Right : last.X, last.Y >= monitor.Bottom - 1 ? monitor.Bottom : last.Y);
            }

            return last;
        }

        /// <summary>
        /// The monitor that wholly contains <paramref name="desktopRect"/>, or null when the
        /// rectangle spans more than one.
        /// </summary>
        internal ScreenRecorder.DirectX.MonitorInfo FindContainingMonitor(Rect desktopRect)
        {
            foreach (var monitor in _monitors)
            {
                if (monitor.Bounds.Contains(desktopRect))
                    return monitor;
            }

            return null;
        }

        /// <summary>
        /// Shows the per-monitor overlays and blocks (nested dispatcher frame) until the user
        /// selects a region or cancels. Returns true when a selection was made.
        /// </summary>
        public bool ShowDialog(RegionSelectionMode initialMode)
        {
            RegionSelectionMode = initialMode;

            _monitors = ScreenRecorder.DirectX.MonitorInfo.GetActiveMonitorInfos();
            foreach (var monitor in _monitors)
                DesktopBounds = Rect.Union(DesktopBounds, monitor.Bounds);

            // Construct every window before showing any: each RegionSelector snapshots the
            // desktop and enumerates windows in its constructor, and must not see (or shoot)
            // the other overlay windows.
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            {
                if (screen.Bounds.Width <= 0 || screen.Bounds.Height <= 0)
                    continue;

                _windows.Add(new RegionSelectorWindow(this, screen, showMenu: screen.Primary));
            }

            if (_windows.Count == 0)
                return false;

            foreach (var window in _windows)
                window.Show();
            (_windows.FirstOrDefault(w => w.ShowsMenu) ?? _windows[0]).Activate();

            _frame = new DispatcherFrame();
            Dispatcher.PushFrame(_frame);

            return RegionSelectionResult != null;
        }

        /// <summary>Propagates a mode change (from the menu window) to every overlay.</summary>
        internal void OnModeChanged(RegionSelectionMode mode)
        {
            if (_syncingMode || _completed)
                return;

            _syncingMode = true;
            try
            {
                RegionSelectionMode = mode;
                Selection = Rect.Empty;
                foreach (var window in _windows)
                    window.RegionSelectionMode = mode;
            }
            finally
            {
                _syncingMode = false;
            }
        }

        internal void Complete(RegionSelectionResult result)
        {
            if (_completed)
                return;
            _completed = true;

            RegionSelectionResult = result;
            foreach (var window in _windows)
                window.Close();

            if (_frame != null)
                _frame.Continue = false;
        }

        internal void Cancel() => Complete(null);

        /// <summary>True when the given focus target lives inside one of the session's windows.</summary>
        internal bool ContainsFocus(IInputElement element)
        {
            if (!(element is DependencyObject d))
                return false;

            var window = Window.GetWindow(d);
            return window is RegionSelectorWindow selectorWindow && _windows.Contains(selectorWindow);
        }
    }
}
