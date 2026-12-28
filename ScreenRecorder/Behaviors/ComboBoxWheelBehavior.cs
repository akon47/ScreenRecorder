using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ScreenRecorder.Behaviors
{
    /// <summary>
    /// Keeps a closed ComboBox from changing its value when the mouse wheel turns.
    /// WPF does that whenever the box still has the keyboard focus, so scrolling a page right after picking a value
    /// silently picks another one. The wheel is passed on to the parent instead, and the page keeps scrolling.
    /// </summary>
    public static class ComboBoxWheelBehavior
    {
        public static readonly DependencyProperty IsIgnoredWhenClosedProperty = DependencyProperty.RegisterAttached(
            "IsIgnoredWhenClosed", typeof(bool), typeof(ComboBoxWheelBehavior), new PropertyMetadata(false, OnChanged));

        public static bool GetIsIgnoredWhenClosed(DependencyObject element) => (bool)element.GetValue(IsIgnoredWhenClosedProperty);

        public static void SetIsIgnoredWhenClosed(DependencyObject element, bool value) => element.SetValue(IsIgnoredWhenClosedProperty, value);

        private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            if (element is not ComboBox box)
            {
                return;
            }

            // ComboBox changes its value in a class handler of its own, so only the preview stage can stop it.
            box.PreviewMouseWheel -= OnPreviewMouseWheel;
            if ((bool)e.NewValue)
            {
                box.PreviewMouseWheel += OnPreviewMouseWheel;
            }
        }

        private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var box = (ComboBox)sender;
            if (e.Handled || box.IsDropDownOpen || !box.IsKeyboardFocusWithin)
            {
                return;
            }

            e.Handled = true;
            (VisualTreeHelper.GetParent(box) as UIElement)?.RaiseEvent(
                new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = box });
        }
    }
}
