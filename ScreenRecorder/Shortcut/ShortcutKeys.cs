using System;
using System.ComponentModel;
using System.Windows.Input;

namespace ScreenRecorder.Shortcut
{
    /// <summary>
    /// Which keys can be a system-wide shortcut. A hot key is taken away from every other
    /// program, so keys one types or edits with must not become one by accident. Pure
    /// functions — unit tested.
    /// </summary>
    internal static class ShortcutKeys
    {
        /// <summary>
        /// The key that was really pressed: Alt combinations, input methods and dead keys
        /// report a placeholder and keep the real key elsewhere.
        /// </summary>
        public static Key Unwrap(Key key, Key systemKey, Key imeProcessedKey, Key deadCharProcessedKey)
        {
            switch (key)
            {
                case Key.System: return systemKey;
                case Key.ImeProcessed: return imeProcessedKey;
                case Key.DeadCharProcessed: return deadCharProcessedKey;
                default: return key;
            }
        }

        /// <summary>Keys the shortcut dialog itself needs: moving between the rows, closing it.</summary>
        public static bool IsForTheDialog(Key key, ModifierKeys modifiers)
        {
            switch (key)
            {
                case Key.Tab: return modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift;
                case Key.Escape: return modifiers == ModifierKeys.None;
                case Key.F4: return modifiers == ModifierKeys.Alt;
                default: return false;
            }
        }

        /// <summary>False for placeholders and for modifier keys on their own.</summary>
        public static bool IsRealKey(Key key)
        {
            switch (key)
            {
                case Key.None:
                case Key.System:
                case Key.ImeProcessed:
                case Key.DeadCharProcessed:
                case Key.LeftAlt:
                case Key.RightAlt:
                case Key.LeftCtrl:
                case Key.RightCtrl:
                case Key.LeftShift:
                case Key.RightShift:
                case Key.LWin:
                case Key.RWin:
                    return false;
                default:
                    return Enum.IsDefined(typeof(Key), key);
            }
        }

        /// <summary>The shortcut for this combination, or null when it must not become one.</summary>
        public static KeyGesture CreateGesture(Key key, ModifierKeys modifiers)
        {
            if (!IsRealKey(key) || IsForTheDialog(key, modifiers))
                return null;

            // Shift counts for nothing here: with it one still types.
            bool combined = (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
            if (!combined && !IsUsableAlone(key))
                return null;

            try
            {
                return new KeyGesture(key, modifiers);
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is InvalidEnumArgumentException)
            {
                return null; // WPF does not accept this combination as a gesture
            }
        }

        /// <summary>Function keys, media keys and the like: nobody types or edits with them.</summary>
        private static bool IsUsableAlone(Key key)
            => (key >= Key.F1 && key <= Key.F24)
               || (key >= Key.BrowserBack && key <= Key.LaunchApplication2)
               || key == Key.Pause || key == Key.Scroll || key == Key.Snapshot;
    }
}
