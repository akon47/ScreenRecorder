using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CustomConverter;
using ScreenRecorder.Theming;

namespace ScreenRecorder.Views
{
    /// <summary>
    /// A transient notification in the bottom-right corner of the primary work area. It never
    /// takes focus, closes by itself after a few seconds, and at most one is shown at a time.
    /// </summary>
    public partial class ToastWindow : Window
    {
        private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);

        /// <summary>A new version is announced once: leave it up long enough to be read.</summary>
        private static readonly TimeSpan UpdateLifetime = TimeSpan.FromSeconds(12);

        private const double ScreenMargin = 16;

        private static ToastWindow _current;

        private readonly Action _onClick;
        private readonly DispatcherTimer _timer;

        private ToastWindow(string title, string detail, Action onClick)
            : this(null, title, detail, onClick, Lifetime)
        {
        }

        /// <param name="heading">The bold first line; null = "Recording saved".</param>
        private ToastWindow(string heading, string line, string detail, Action onClick, TimeSpan lifetime)
        {
            InitializeComponent();

            if (heading != null)
                TitleText.Text = heading;

            FileNameText.Text = line;
            FileNameText.Visibility = string.IsNullOrEmpty(line) ? Visibility.Collapsed : Visibility.Visible;
            DetailText.Text = detail;
            DetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
            _onClick = onClick;
            if (onClick == null)
                Cursor = Cursors.Arrow;

            _timer = new DispatcherTimer { Interval = lifetime };
            _timer.Tick += (s, e) => Close();
        }

        /// <summary>Announces a new version; clicking runs <paramref name="onClick"/> (the update window).</summary>
        /// <param name="prepare">Runs on the window before it is shown, or null.</param>
        public static void ShowUpdateAvailable(string version, Action onClick, Action<Window> prepare = null)
        {
            var toast = new ToastWindow(
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.UpdateAvailableFormat, version),
                Properties.Resources.UpdateClickToUpdate, null, onClick, UpdateLifetime);
            toast.UseUpdateIcon();
            Replace(toast, prepare);
        }

        /// <summary>Tells that the app now runs <paramref name="version"/>.</summary>
        public static void ShowUpdated(string version, Action<Window> prepare = null)
        {
            Replace(new ToastWindow(
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.UpdatedToFormat, version),
                null, null, null, Lifetime), prepare);
        }

        private void UseUpdateIcon()
        {
            IconText.Text = (string)FindResource("Glyph.Update");
            IconText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        }

        private static void Replace(ToastWindow toast, Action<Window> prepare)
        {
            _current?.Close();
            _current = toast;
            prepare?.Invoke(toast);
            _current.Show();
        }

        /// <summary>Announces that <paramref name="filePath"/> was saved; clicking runs <paramref name="onClick"/>.</summary>
        public static void ShowSaved(string filePath, Action onClick, Action<Window> prepare = null)
        {
            string size = null;
            try
            {
                size = TimeFormatter.FormatBytes(new FileInfo(filePath).Length);
            }
            catch
            {
            }

            Replace(new ToastWindow(Path.GetFileName(filePath), size, onClick), prepare);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            // Never activate (do not steal focus from what the user is doing) and stay out of Alt+Tab.
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE,
                new IntPtr(style | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW));

            // On the primary monitor from the start, so that it is laid out in that one's scale.
            PlaceInCorner();
        }

        private void PlaceInCorner()
        {
            Rect workArea = DesktopPlacement.ToRect(System.Windows.Forms.Screen.PrimaryScreen.WorkingArea);
            Rect bounds = DesktopPlacement.GetBounds(this);
            double margin = ScreenMargin * DesktopPlacement.GetScale(this);
            DesktopPlacement.MoveTo(this, workArea.Right - bounds.Width - margin, workArea.Bottom - bounds.Height - margin);
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);

            // Replaced by another notification before it was drawn once.
            if (!ReferenceEquals(_current, this))
                return;

            PlaceInCorner();
            if (!IsMouseOver)
                _timer.Start();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);

            try
            {
                _onClick?.Invoke();
            }
            finally
            {
                Close();
            }
        }

        // Keep it up while the pointer rests on it.
        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            _timer.Stop();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _timer.Start();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosed(EventArgs e)
        {
            _timer.Stop();
            if (ReferenceEquals(_current, this))
                _current = null;
            base.OnClosed(e);
        }
    }
}
