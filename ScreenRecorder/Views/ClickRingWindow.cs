using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ScreenRecorder.Theming;

namespace ScreenRecorder.Views
{
    /// <summary>
    /// The click highlight: a ring that expands and fades at the click position. One small
    /// click-through, never-focused overlay window, reused for every click. Unlike the app's
    /// other windows it is NOT hidden from capture — being recorded is its whole purpose.
    /// </summary>
    public sealed class ClickRingWindow : Window
    {
        private const double Size = 64;
        private static readonly Duration AnimationDuration = new Duration(TimeSpan.FromMilliseconds(380));

        private static readonly Brush LeftBrush = Frozen(Color.FromRgb(0xFF, 0xC8, 0x00));   // amber
        private static readonly Brush RightBrush = Frozen(Color.FromRgb(0x4C, 0xC2, 0xFF));  // blue

        private readonly Ellipse _ring;
        private const double RingSize = Size - 8;

        // Around the middle of the ring itself, which is smaller than the window.
        private readonly ScaleTransform _scale = new ScaleTransform(0.3, 0.3, RingSize / 2, RingSize / 2);

        public ClickRingWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = Size;
            Height = Size;

            _ring = new Ellipse
            {
                Width = RingSize,
                Height = RingSize,
                StrokeThickness = 4,
                Opacity = 0,
                RenderTransform = _scale,
                RenderTransformOrigin = new Point(0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Content = _ring;
        }

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style
                | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW));
        }

        /// <summary>Above every other topmost window (menus, tooltips): being topmost only keeps it above ordinary ones.</summary>
        private void BringToTop()
        {
            NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        /// <summary>Plays the ring centered on <paramref name="center"/> (desktop pixels).</summary>
        public void Play(Point center, bool rightButton)
        {
            // Onto the monitor first: its scale decides how many pixels the ring is.
            DesktopPlacement.MoveTo(this, center.X, center.Y);
            double size = Size * DesktopPlacement.GetScale(this);
            DesktopPlacement.SetBounds(this, new Rect(center.X - size / 2, center.Y - size / 2, size, size));
            _ring.Stroke = rightButton ? RightBrush : LeftBrush;

            if (!IsVisible)
                Show();

            BringToTop();
            var grow = new DoubleAnimation(0.3, 1.0, AnimationDuration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            var fade = new DoubleAnimation(0.95, 0.0, AnimationDuration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };

            // The menu a click opens appears only after the ring, on top of it.
            fade.CurrentTimeInvalidated += (s, e) => BringToTop();

            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            _ring.BeginAnimation(OpacityProperty, fade);
        }
    }
}
