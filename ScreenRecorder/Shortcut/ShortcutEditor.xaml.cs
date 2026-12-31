using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ScreenRecorder.Shortcut
{
    /// <summary>
    /// Edits one <see cref="IShortcut"/>: while the box has focus, the next key combination
    /// pressed becomes the shortcut.
    /// </summary>
    public partial class ShortcutEditor : UserControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(ShortcutEditor), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty ShortcutProperty = DependencyProperty.Register(
            nameof(Shortcut), typeof(IShortcut), typeof(ShortcutEditor), new PropertyMetadata(null));

        public static readonly DependencyProperty ShortcutEditableProperty = DependencyProperty.Register(
            nameof(ShortcutEditable), typeof(bool), typeof(ShortcutEditor), new PropertyMetadata(true));

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public IShortcut Shortcut
        {
            get => (IShortcut)GetValue(ShortcutProperty);
            set => SetValue(ShortcutProperty, value);
        }

        public bool ShortcutEditable
        {
            get => (bool)GetValue(ShortcutEditableProperty);
            set => SetValue(ShortcutEditableProperty, value);
        }

        public ShortcutEditor()
        {
            InitializeComponent();
        }

        private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = ShortcutKeys.Unwrap(e.Key, e.SystemKey, e.ImeProcessedKey, e.DeadCharProcessedKey);

            // Keyboard.Modifiers never reports the Windows key: without this Win+F9 became F9.
            ModifierKeys modifiers = Keyboard.Modifiers;
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))
                modifiers |= ModifierKeys.Windows;

            if (ShortcutKeys.IsForTheDialog(key, modifiers))
                return;

            e.Handled = true;

            if (!ShortcutEditable || Shortcut == null)
                return;

            KeyGesture gesture = ShortcutKeys.CreateGesture(key, modifiers);
            if (gesture != null)
                Shortcut.KeyGesture = gesture;
        }

        private void button_deleteShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (Shortcut != null)
                Shortcut.KeyGesture = null;
        }
    }
}
