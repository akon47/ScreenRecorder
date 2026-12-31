using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using ScreenRecorder.Region;
using ScreenRecorder.Shortcut;
using ScreenRecorder.ViewModels;
using ScreenRecorder.Views;

namespace ScreenRecorder.Services
{
    /// <summary>
    /// Everything the app shows or opens outside its main window. View models and services
    /// talk to this interface, so their logic can be tested without any UI.
    /// </summary>
    public interface IDialogService
    {
        /// <summary>Shows a modal error message.</summary>
        void ShowError(string message);

        /// <summary>Lets the user pick a folder; null when cancelled.</summary>
        string PickFolder(string description, string initialPath);

        /// <summary>
        /// Lets the user pick an area, a window or a display on screen. Returns null when
        /// cancelled; <paramref name="lastMode"/> is the mode the selector was left in.
        /// </summary>
        RegionSelectionResult SelectRegion(RegionSelectionMode initialMode, out RegionSelectionMode lastMode);

        /// <summary>Opens the keyboard-shortcut editor (modal).</summary>
        void ShowShortcutEditor(IReadOnlyList<ShortcutBinding> shortcuts);

        /// <summary>Opens a folder in File Explorer, selecting <paramref name="selectFile"/> when given.</summary>
        void OpenFolder(string folder, string selectFile = null);

        /// <summary>Briefly tells the user a recording was saved (click opens its folder).</summary>
        void ShowSavedNotification(string filePath);

        /// <summary>Tells the user, once, that <paramref name="version"/> is available (click: <paramref name="onClick"/>).</summary>
        void ShowUpdateNotification(string version, Action onClick);

        /// <summary>Briefly tells the user the app now runs <paramref name="version"/>.</summary>
        void ShowUpdatedNotification(string version);

        /// <summary>
        /// Opens the update window on <paramref name="viewModel"/> and starts it; when one is
        /// open already, that one comes to the front instead.
        /// </summary>
        void ShowUpdateWindow(UpdateViewModel viewModel);

        /// <summary>Opens a web page in the default browser.</summary>
        void OpenUrl(string url);
    }

    public sealed class DialogService : IDialogService
    {
        private readonly CaptureExclusionService _exclusion;

        /// <param name="exclusion">Keeps these windows out of a recording that runs, or begins while one is open.</param>
        public DialogService(CaptureExclusionService exclusion)
        {
            _exclusion = exclusion ?? throw new ArgumentNullException(nameof(exclusion));
        }

        private static Window Owner
        {
            get
            {
                Window main = Application.Current?.MainWindow;
                return main != null && main.IsLoaded && main.WindowState != WindowState.Minimized ? main : null;
            }
        }

        public void ShowError(string message)
        {
            MessageDialog.Show(Owner, message, _exclusion.Register);
        }

        public string PickFolder(string description, string initialPath)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = description,
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(initialPath) ? initialPath : string.Empty,
            };

            return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
        }

        public RegionSelectionResult SelectRegion(RegionSelectionMode initialMode, out RegionSelectionMode lastMode)
        {
            var session = new RegionSelectorSession();
            bool selected = session.ShowDialog(initialMode);
            lastMode = session.RegionSelectionMode;
            return selected ? session.RegionSelectionResult : null;
        }

        public void ShowShortcutEditor(IReadOnlyList<ShortcutBinding> shortcuts)
        {
            // While the editor is open, typed key combinations must not trigger their commands.
            GlobalHotKey.PassthroughGlobalHotKey = true;
            try
            {
                var window = new ShortcutEditorWindow(shortcuts) { Owner = Owner };
                _exclusion.Register(window);
                window.ShowDialog();
            }
            finally
            {
                GlobalHotKey.PassthroughGlobalHotKey = false;
            }
        }

        public void OpenFolder(string folder, string selectFile = null)
        {
            try
            {
                if (!string.IsNullOrEmpty(selectFile) && File.Exists(selectFile))
                    Process.Start("explorer.exe", $"/select,\"{selectFile}\"");
                else if (Directory.Exists(folder))
                    Process.Start("explorer.exe", $"\"{folder}\"");
            }
            catch
            {
                // Explorer unavailable: nothing useful to tell the user.
            }
        }

        public void ShowSavedNotification(string filePath)
        {
            try
            {
                ToastWindow.ShowSaved(filePath, () => OpenFolder(Path.GetDirectoryName(filePath), filePath), _exclusion.Register);
            }
            catch
            {
            }
        }

        public void ShowUpdateNotification(string version, Action onClick)
        {
            try
            {
                ToastWindow.ShowUpdateAvailable(version, onClick, _exclusion.Register);
            }
            catch
            {
            }
        }

        public void ShowUpdatedNotification(string version)
        {
            try
            {
                ToastWindow.ShowUpdated(version, _exclusion.Register);
            }
            catch
            {
            }
        }

        private UpdateWindow _updateWindow;

        public void ShowUpdateWindow(UpdateViewModel viewModel)
        {
            if (_updateWindow != null)
            {
                _updateWindow.Activate();
                return;
            }

            var window = new UpdateWindow(viewModel);
            window.Closed += (s, e) => _updateWindow = null;
            _updateWindow = window;
            _exclusion.Register(window);
            window.Show();
            window.Activate();

            _ = viewModel.StartAsync();
        }

        public void OpenUrl(string url)
        {
            // Only web addresses: this ends up in the shell, which would run anything else.
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps)
                return;

            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch
            {
                // No browser: nothing useful to tell the user.
            }
        }
    }
}
