using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ScreenRecorder.Theming
{
    /// <summary>
    /// Picks how text is drawn from the scale of the monitor it is on.
    ///
    /// At 100 % small text is only sharp when it is fitted to the pixels
    /// (<see cref="TextFormattingMode.Display"/>). That mode also rounds every character's width to
    /// whole pixels, which spaces text unevenly on a scaled display. From 125 % on, strokes are
    /// thick enough to be sharp without it, so the font's own widths
    /// (<see cref="TextFormattingMode.Ideal"/>) are used there.
    /// </summary>
    internal static class TextClarity
    {
        private const double IdealScale = 1.25;

        internal static TextFormattingMode ModeFor(double scale)
            => scale >= IdealScale ? TextFormattingMode.Ideal : TextFormattingMode.Display;

        private static void Apply(DependencyObject element, double scale)
            => TextOptions.SetTextFormattingMode(element, ModeFor(scale));

        /// <summary>
        /// Covers every window, menu and tooltip of the app from now on (menus and tooltips open
        /// in windows of their own and do not inherit it). Call once, before the first window.
        /// </summary>
        public static void Register()
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnShown));
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnShown));
            EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler(OnShown));
            EventManager.RegisterClassHandler(typeof(Window), Window.DpiChangedEvent, new DpiChangedEventHandler(
                (sender, e) => Apply((DependencyObject)sender, e.NewDpi.PixelsPerDip)));
        }

        private static void OnShown(object sender, RoutedEventArgs e)
        {
            if (sender is Visual visual)
                Apply(visual, VisualTreeHelper.GetDpi(visual).PixelsPerDip);
        }
    }
}
