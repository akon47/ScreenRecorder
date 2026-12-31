using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Services;
using ScreenRecorder.Shortcut;

namespace ScreenRecorder.AppTests.Settings
{
    /// <summary>What the shortcut editor accepts, and what happens when the keys are taken. No real hot key is registered.</summary>
    [TestClass]
    public sealed class ShortcutKeysTests
    {
        private const ModifierKeys None = ModifierKeys.None, Shift = ModifierKeys.Shift, Ctrl = ModifierKeys.Control,
            Alt = ModifierKeys.Alt, Win = ModifierKeys.Windows;

        [TestMethod]
        [DataRow(Key.F9, None)]
        [DataRow(Key.F9, Shift)]
        [DataRow(Key.F9, Win)]
        [DataRow(Key.Pause, None)]
        [DataRow(Key.Snapshot, None)]
        [DataRow(Key.MediaPlayPause, None)]
        [DataRow(Key.R, Alt | Shift)]
        [DataRow(Key.Back, Ctrl)]
        [DataRow(Key.X, Ctrl | Win)]
        public void Accepted(Key key, ModifierKeys modifiers)
        {
            KeyGesture gesture = ShortcutKeys.CreateGesture(key, modifiers);

            Assert.IsNotNull(gesture);
            Assert.AreEqual(key, gesture.Key);
            Assert.AreEqual(modifiers, gesture.Modifiers);
        }

        [TestMethod]
        [DataRow(Key.A, None)]
        [DataRow(Key.A, Shift)]
        [DataRow(Key.Back, None)]
        [DataRow(Key.Delete, None)]
        [DataRow(Key.Enter, None)]
        [DataRow(Key.Enter, Shift)]
        [DataRow(Key.Space, None)]
        [DataRow(Key.Space, Shift)]
        [DataRow(Key.Left, None)]
        [DataRow(Key.OemComma, None)]
        [DataRow(Key.Tab, Shift)]
        [DataRow(Key.F4, Alt)]
        [DataRow(Key.LeftCtrl, Ctrl)]
        [DataRow(Key.LWin, Win)]
        [DataRow(Key.None, Ctrl)]
        [DataRow(Key.ImeProcessed, None)]
        [DataRow(Key.ImeProcessed, Ctrl)]
        [DataRow(Key.DeadCharProcessed, Ctrl)]
        [DataRow((Key)9999, Ctrl)]
        public void Refused(Key key, ModifierKeys modifiers)
            => Assert.IsNull(ShortcutKeys.CreateGesture(key, modifiers));

        [TestMethod]
        [DataRow(Key.Tab, None, true)]
        [DataRow(Key.Tab, Shift, true)]
        [DataRow(Key.Tab, Ctrl, false)]
        [DataRow(Key.Escape, None, true)]
        [DataRow(Key.Escape, Ctrl, false)]
        [DataRow(Key.F4, Alt, true)]
        [DataRow(Key.F4, None, false)]
        public void KeysTheDialogNeeds_AreLeftToIt(Key key, ModifierKeys modifiers, bool expected)
            => Assert.AreEqual(expected, ShortcutKeys.IsForTheDialog(key, modifiers));

        [TestMethod]
        public void Unwrap_FindsTheKeyThatWasPressed()
        {
            Assert.AreEqual(Key.R, ShortcutKeys.Unwrap(Key.System, Key.R, Key.None, Key.None));
            Assert.AreEqual(Key.K, ShortcutKeys.Unwrap(Key.ImeProcessed, Key.None, Key.K, Key.None));
            Assert.AreEqual(Key.E, ShortcutKeys.Unwrap(Key.DeadCharProcessed, Key.None, Key.None, Key.E));
            Assert.AreEqual(Key.F9, ShortcutKeys.Unwrap(Key.F9, Key.None, Key.None, Key.None));
        }

        [TestMethod]
        [DataRow(Key.DeadCharProcessed, Ctrl)]
        [DataRow(Key.ImeProcessed, None)]
        [DataRow((Key)9999, Ctrl)]
        [DataRow(Key.F9, (ModifierKeys)99)]
        public void StoredNonsense_IsNoShortcut_AndNoCrash(Key key, ModifierKeys modifiers)
            => Assert.IsNull(new ShortcutSetting { Key = key, Modifiers = modifiers }.ToGesture());

        #region Keys that something else holds

        /// <summary>Hands out each combination once, like Windows does.</summary>
        private sealed class FakeWindows
        {
            public readonly HashSet<string> Taken = new HashSet<string>();

            public IHotKey Register(KeyGesture gesture, Action callback)
            {
                string keys = KeyGestureFormatter.Format(gesture);
                return new HotKey(this, keys, Taken.Add(keys));
            }

            private sealed class HotKey : IHotKey
            {
                private readonly FakeWindows _owner;
                private readonly string _keys;

                public HotKey(FakeWindows owner, string keys, bool registered)
                {
                    _owner = owner;
                    _keys = keys;
                    IsRegistered = registered;
                }

                public bool IsRegistered { get; private set; }

                public void Dispose()
                {
                    if (IsRegistered)
                        _owner.Taken.Remove(_keys);
                    IsRegistered = false;
                }
            }
        }

        private static readonly ICommand Nothing = new RelayCommand(() => { });

        [TestMethod]
        public void KeysOfAnotherProgram_AreShownAsInUse_AndTakenOnceTheyAreFree()
        {
            var windows = new FakeWindows();
            windows.Taken.Add("F9");
            using var binding = new ShortcutBinding("id", "Start", Nothing, null, windows.Register);
            var changes = new List<string>();
            binding.PropertyChanged += (s, e) => changes.Add(e.PropertyName);

            binding.KeyGesture = new KeyGesture(Key.F9);

            Assert.IsTrue(binding.IsInUse);
            CollectionAssert.Contains(changes, nameof(ShortcutBinding.IsInUse));

            binding.Retry();
            Assert.IsTrue(binding.IsInUse);

            windows.Taken.Clear();
            changes.Clear();
            binding.Retry();
            Assert.IsFalse(binding.IsInUse);
            CollectionAssert.Contains(changes, nameof(ShortcutBinding.IsInUse));

            binding.KeyGesture = null;
            Assert.IsFalse(binding.IsInUse, "no shortcut is not a shortcut that is in use");
        }

        [TestMethod]
        public void KeysGivenUpByOneShortcut_GoToTheOneWaitingForThem()
        {
            StaRunner.Run(() =>
            {
                var windows = new FakeWindows();
                using var temp = new TempDirectory();
                using var store = new SettingsStore(temp.Path);
                using var service = new ShortcutService(store, windows.Register);
                ShortcutBinding first = service.Register("first", "First", Nothing, new KeyGesture(Key.F9));
                ShortcutBinding second = service.Register("second", "Second", Nothing, new KeyGesture(Key.F9));
                Assert.IsFalse(first.IsInUse);
                Assert.IsTrue(second.IsInUse, "both cannot have the same keys");

                first.KeyGesture = new KeyGesture(Key.F10);
                StaRunner.PumpUntilIdle();

                Assert.IsFalse(second.IsInUse);
                CollectionAssert.AreEquivalent(new[] { "F9", "F10" }, windows.Taken.ToArray());
            });
        }

        #endregion
    }
}
