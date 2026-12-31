using System.Windows.Input;

namespace ScreenRecorder.Shortcut
{
    public interface IShortcut
    {
        KeyGesture KeyGesture { get; set; }

        string KeyGestureString { get; }

        Key Key { get; }

        ModifierKeys Modifiers { get; }

        KeyGesture DefaultKeyGesture { get; }

        /// <summary>The keys are assigned but do nothing: something else holds them.</summary>
        bool IsInUse { get; }
    }
}
