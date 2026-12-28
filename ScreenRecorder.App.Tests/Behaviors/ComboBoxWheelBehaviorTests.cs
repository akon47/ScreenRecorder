using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Behaviors;

namespace ScreenRecorder.AppTests.Behaviors
{
    [TestClass]
    public sealed class ComboBoxWheelBehaviorTests
    {
        /// <summary>WPF changes a focused, closed ComboBox on every wheel notch; scrolling the settings must not.</summary>
        [DataTestMethod]
        [DataRow(-120)]
        [DataRow(120)]
        public void Wheel_OverAClosedComboBox_KeepsTheValueAndScrollsTheParent(int delta)
        {
            StaRunner.Run(() =>
            {
                var combo = new ComboBox { ItemsSource = new[] { 24, 30, 60 }, SelectedItem = 30 };
                ComboBoxWheelBehavior.SetIsIgnoredWhenClosed(combo, true);
                var panel = new StackPanel();
                panel.Children.Add(combo);
                int parentWheels = 0;
                panel.MouseWheel += (_, _) => parentWheels++;

                // An invisible window is enough for the keyboard focus.
                using var source = new HwndSource(new HwndSourceParameters("combo") { WindowStyle = 0, Width = 200, Height = 100 });
                source.RootVisual = panel;
                Keyboard.Focus(combo);
                Assert.IsTrue(combo.IsKeyboardFocusWithin);

                // Like real input: the bubbling event only follows a preview nobody handled.
                var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
                combo.RaiseEvent(preview);
                if (!preview.Handled)
                    combo.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });

                Assert.AreEqual(30, combo.SelectedItem);
                Assert.AreEqual(1, parentWheels);
            });
        }
    }
}
