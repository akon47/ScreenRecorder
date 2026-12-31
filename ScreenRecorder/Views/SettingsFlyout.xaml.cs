using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenRecorder.Theming;
using ScreenRecorder.ViewModels;

namespace ScreenRecorder.Views
{
    /// <summary>
    /// The settings flyout window: opens next to the toolbar and closes itself as soon as it
    /// loses focus (light dismiss) or Esc is pressed — except while one of its own dialogs
    /// (folder picker, shortcut editor) is open.
    /// </summary>
    public partial class SettingsFlyout : Window
    {
        private const double Gap = 6;

        private readonly SettingsViewModel _viewModel;
        private readonly ICommand _openShortcutSettings;
        private bool _dialogOpen;
        private bool _closing;
        private Window _anchor;

        public SettingsFlyout(SettingsViewModel viewModel, ICommand openShortcutSettings)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _openShortcutSettings = openShortcutSettings;

            InitializeComponent();
            DataContext = viewModel;
        }

        /// <summary>
        /// Shows the flyout under <paramref name="anchor"/> (above it when there is no room
        /// below), kept inside the anchor's work area.
        /// </summary>
        public void ShowBelow(Window anchor)
        {
            Rect anchorBounds = DesktopPlacement.GetBounds(anchor);
            double gap = Gap * DesktopPlacement.GetScale(anchor);
            DesktopPlacement.MoveTo(this, anchorBounds.Left, anchorBounds.Bottom + gap);
            Show();
            Activate();

            // The height is only known once laid out (SizeToContent).
            _anchor = anchor;
            Place();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);

            // "Advanced settings" makes it much taller: where it just fitted it may not any more.
            if (_anchor != null && !_closing)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Place));
        }

        private void Place()
        {
            if (_closing)
                return;

            Window anchor = _anchor;
            Rect anchorBounds = DesktopPlacement.GetBounds(anchor);
            double gap = Gap * DesktopPlacement.GetScale(anchor);
            var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(anchor).Handle);
            Rect place = DesktopPlacement.PlaceBelow(anchorBounds, DesktopPlacement.GetBounds(this).Size, gap,
                DesktopPlacement.ToRect(screen.WorkingArea));
            DesktopPlacement.MoveTo(this, place.X, place.Y);
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);

            if (!_dialogOpen && !_closing)
                Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            _closing = true;
            base.OnClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            if (e.Key == Key.Escape && !e.Handled)
            {
                e.Handled = true;
                Close();
            }
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
            => RunDialog(() => _viewModel.BrowseRecordDirectoryCommand.Execute(null));

        private void ShortcutButton_Click(object sender, RoutedEventArgs e)
            => RunDialog(() => _openShortcutSettings?.Execute(null));

        /// <summary>Runs a modal dialog without the resulting focus loss dismissing the flyout.</summary>
        private void RunDialog(Action show)
        {
            _dialogOpen = true;
            try
            {
                show();
            }
            finally
            {
                _dialogOpen = false;
                if (!_closing)
                    Activate();
            }
        }
    }
}
