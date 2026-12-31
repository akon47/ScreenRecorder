using System;
using System.Windows;
using ScreenRecorder.ViewModels;

namespace ScreenRecorder.Views
{
    /// <summary>
    /// The update window (see <see cref="UpdateViewModel"/>). Not modal: the toolbar stays
    /// usable while a download runs. Closing it abandons whatever it was doing.
    /// </summary>
    public partial class UpdateWindow : Window
    {
        private readonly UpdateViewModel _viewModel;

        internal UpdateViewModel ViewModel => _viewModel;

        public UpdateWindow(UpdateViewModel viewModel)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            InitializeComponent();
            DataContext = viewModel;
            viewModel.CloseRequested += OnCloseRequested;
        }

        private void OnCloseRequested(object sender, EventArgs e) => Close();

        protected override void OnClosed(EventArgs e)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
            _viewModel.OnWindowClosed();
            base.OnClosed(e);
        }
    }
}
