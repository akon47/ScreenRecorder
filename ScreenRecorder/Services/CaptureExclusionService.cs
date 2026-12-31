using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenRecorder.Theming;

namespace ScreenRecorder.Services
{
    /// <summary>
    /// Keeps the recorder's own windows out of its recordings
    /// (<c>SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)</c>): they stay visible on the
    /// monitor but are invisible to screen capture. Windows register once; the recording
    /// service switches exclusion on just before capture starts and off when it ends, so the
    /// app is still visible to other capture tools (screenshots, remote control) while idle.
    /// Tooltips and menus are windows of their own that come and go: those are found by
    /// looking at the thread's windows whenever one opens.
    /// </summary>
    public sealed class CaptureExclusionService : IDisposable
    {
        /// <summary>A tooltip or menu has opened (class handlers cannot be removed, so they only pass it on).</summary>
        private static event Action PopupOpened;

        static CaptureExclusionService()
        {
            RoutedEventHandler opened = (s, e) => PopupOpened?.Invoke();
            EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, opened, handledEventsToo: true);
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, opened, handledEventsToo: true);
            EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, opened, handledEventsToo: true);
        }

        private readonly List<WeakReference<Window>> _windows = new List<WeakReference<Window>>();
        private bool _active;

        public CaptureExclusionService() => PopupOpened += OnPopupOpened;

        public void Dispose() => PopupOpened -= OnPopupOpened;

        private void OnPopupOpened()
        {
            if (!_active)
                return;

            ApplyToPopups(true);

            // A submenu says that it opens before its window exists.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => ApplyToPopups(_active)));
        }

        /// <summary>Applies the state to every popup window (tooltip, menu, drop-down) of this thread.</summary>
        private static void ApplyToPopups(bool exclude)
        {
            NativeMethods.EnumThreadWindows(NativeMethods.GetCurrentThreadId(), (hwnd, _) =>
            {
                // The type is internal to WPF; a window of the app itself has a Window as its root.
                if (HwndSource.FromHwnd(hwnd)?.RootVisual?.GetType().Name == "PopupRoot")
                    Apply(hwnd, exclude);
                return true;
            }, IntPtr.Zero);
        }

        /// <summary>True while registered windows are being hidden from capture.</summary>
        public bool IsActive => _active;

        /// <summary>
        /// Registers a window to follow the exclusion state for its whole lifetime (the current
        /// state is applied as soon as the window has a handle).
        /// </summary>
        public void Register(Window window)
        {
            if (window == null)
                return;

            _windows.Add(new WeakReference<Window>(window));

            if (PresentationSource.FromVisual(window) is HwndSource)
                Apply(window, _active);
            else
                window.SourceInitialized += (s, e) => Apply(window, _active);
        }

        /// <summary>Turns exclusion on or off for every registered window. UI thread only.</summary>
        public void SetActive(bool active)
        {
            _active = active;

            for (int i = _windows.Count - 1; i >= 0; i--)
            {
                if (_windows[i].TryGetTarget(out Window window))
                    Apply(window, active);
                else
                    _windows.RemoveAt(i);
            }

            ApplyToPopups(active); // a menu can be open while a shortcut starts the recording
        }

        /// <summary>Hides one window from capture regardless of the shared state (overlays).</summary>
        public static void ExcludeAlways(Window window)
        {
            if (window == null)
                return;

            if (PresentationSource.FromVisual(window) is HwndSource)
                Apply(window, true);
            else
                window.SourceInitialized += (s, e) => Apply(window, true);
        }

        private static void Apply(Window window, bool exclude)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
                Apply(hwnd, exclude);
        }

        // Always set, never compared first: for a hidden window Windows reports "not excluded"
        // and excludes it all the same once it is shown again.
        private static void Apply(IntPtr hwnd, bool exclude)
            => NativeMethods.SetWindowDisplayAffinity(hwnd, exclude ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE);

        /// <summary>True when the window with this handle is hidden from capture (by anyone).</summary>
        public static bool IsExcluded(IntPtr hwnd)
        {
            return NativeMethods.GetWindowDisplayAffinity(hwnd, out uint affinity)
                   && affinity == NativeMethods.WDA_EXCLUDEFROMCAPTURE;
        }
    }
}
