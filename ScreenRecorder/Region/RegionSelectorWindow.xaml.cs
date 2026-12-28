using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenRecorder.Theming;

namespace ScreenRecorder.Region
{
    /// <summary>
    /// One selection overlay covering exactly ONE monitor, created and coordinated by
    /// <see cref="RegionSelectorSession"/>. A window is drawn in the scale of a single monitor, so
    /// one window spanning a 100 % and a 200 % monitor could match only one of them.
    /// </summary>
    public partial class RegionSelectorWindow : Window
    {
        public RegionSelectionMode RegionSelectionMode
        {
            get { return (RegionSelectionMode)GetValue(RegionSelectionModeProperty); }
            set { SetValue(RegionSelectionModeProperty, value); }
        }
        public static readonly DependencyProperty RegionSelectionModeProperty =
            DependencyProperty.Register("RegionSelectionMode", typeof(RegionSelectionMode), typeof(RegionSelectorWindow),
            new PropertyMetadata(RegionSelectionMode.UserRegion, OnRegionSelectionModePropertyChanged));

        private static void OnRegionSelectionModePropertyChanged(DependencyObject source, DependencyPropertyChangedEventArgs e)
        {
            if (source is RegionSelectorWindow window)
                window._session?.OnModeChanged((RegionSelectionMode)e.NewValue);
        }

        private readonly RegionSelectorSession _session;

        /// <summary>The mode-switch menu is shown on the primary monitor's window only.</summary>
        internal bool ShowsMenu { get; }

        internal RegionSelectorWindow(RegionSelectorSession session, System.Windows.Forms.Screen screen, bool showMenu)
        {
            _session = session;
            ShowsMenu = showMenu;

            InitializeComponent();

            RegionSelectionMode = session.RegionSelectionMode;

            var bounds = screen.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                throw new InvalidOperationException("width or height is zero");
            }

            if (!showMenu)
            {
                regionMenuRoot.Visibility = Visibility.Collapsed;
            }

            Background = CaptureScreen(bounds);

            // Exactly the monitor, pixel for pixel, whatever its scale.
            DesktopPlacement.SetBounds(this, DesktopPlacement.ToRect(bounds));

            regionSelector.Attach(session, screen.DeviceName, new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
            regionSelector.StartSelection();
        }

        /// <summary>
        /// The monitor as it is now, to be shown frozen behind the selection. When Windows does
        /// not let it be read, the live screen shows through instead (one step from fully
        /// transparent, so that the mouse still reaches this window).
        /// </summary>
        private static Brush CaptureScreen(System.Drawing.Rectangle bounds)
        {
            Brush brush;
            try
            {
                using var bitmap = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
                using (var g = System.Drawing.Graphics.FromImage(bitmap))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, System.Drawing.CopyPixelOperation.SourceCopy);
                }

                brush = new ImageBrush(ToImageSource(bitmap));
            }
            catch (System.ComponentModel.Win32Exception)
            {
                brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            }

            brush.Freeze();
            return brush;
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll", EntryPoint = "DeleteObject")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        private static ImageSource ToImageSource(System.Drawing.Bitmap bitmap)
        {
            IntPtr handle = bitmap.GetHbitmap();
            try
            {
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    handle, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(handle);
            }
        }

        /// <summary>Redraws the selection (the shared drag rectangle changed).</summary>
        internal void InvalidateSelection() => regionSelector.InvalidateVisual();

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (ShowsMenu)
            {
                Focus();
            }
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);

            // Focus hopping between the session's overlays (clicking another monitor) must not
            // cancel; focus leaving the session (alt-tab, another app window) must.
            if (!_session.ContainsFocus(e.NewFocus))
            {
                _session.Cancel();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.Key)
            {
                case Key.Escape:
                    _session.Cancel();
                    break;
            }
        }

        private void regionSelector_RegionSelected(object sender, RegionSelectedEventArgs e)
        {
            if (e.IsCancelled)
            {
                _session.Cancel();
            }
            else
            {
                // No device name = the area spans monitors: only its desktop rectangle is meaningful.
                Rect monitorRelative = e.DeviceName == null
                    ? Rect.Empty
                    : Rect.Offset(e.Region, -e.DisplayBounds.X, -e.DisplayBounds.Y);

                _session.Complete(new RegionSelectionResult(e.DeviceName, monitorRelative, e.Region, e.WindowHandle, e.RegionSelectionMode));
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            _session.Cancel();
        }
    }
}
