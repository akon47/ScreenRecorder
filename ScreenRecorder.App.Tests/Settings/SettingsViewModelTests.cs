using System;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Data;
using MediaEncoder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.AppTests.Update;
using ScreenRecorder.AudioSource;
using ScreenRecorder.Encoder;
using ScreenRecorder.Models;
using ScreenRecorder.Services;
using ScreenRecorder.ViewModels;

namespace ScreenRecorder.AppTests.Settings
{
    /// <summary>Choices the user made must survive the lists they were made from.</summary>
    [TestClass]
    public sealed class SettingsViewModelTests
    {
        private static void With(Action<AppSettings, SettingsViewModel, RecordingService> test, Action<AppSettings> prepare = null)
        {
            // What a probe of the encoders found is put in place: tests must not open any.
            FieldInfo table = typeof(HardwareEncoders).GetField("_usable", BindingFlags.NonPublic | BindingFlags.Static);
            object before = table.GetValue(null);
            try
            {
                table.SetValue(null, new bool[3, 3]);
                StaRunner.Run(() =>
                {
                    using var temp = new TempDirectory();
                    using var store = new SettingsStore(temp.Path);
                    store.Settings.RecordDirectory = temp.Path;
                    prepare?.Invoke(store.Settings);
                    var dialogs = new FakeUpdateDialogs();
                    using var exclusion = new CaptureExclusionService();
                    using var recording = new RecordingService(store.Settings, dialogs, exclusion);
                    using var viewModel = new SettingsViewModel(store, recording, dialogs);
                    test(store.Settings, viewModel, recording);
                });
            }
            finally
            {
                table.SetValue(null, before);
            }
        }

        [TestMethod]
        public void QuickSync_IsNotNamed_WhereConstantQualityDoesNotUseIt()
        {
            With((settings, viewModel, recording) =>
            {
                typeof(HardwareEncoders).GetField("_usable", BindingFlags.NonPublic | BindingFlags.Static)
                    .SetValue(null, new[,] { { false, true, false }, { false, true, false }, { false, true, false } });
                recording.IsHardwareDetected = true;
                StringAssert.Contains(viewModel.VideoCodecs[0].Name, "Quick Sync");
                Assert.AreEqual(3, viewModel.VideoCodecs.Count);

                settings.QualityMode = RecordQualityMode.High;

                Assert.IsFalse(viewModel.VideoCodecs[0].Name.Contains("Quick Sync"), viewModel.VideoCodecs[0].Name);
                Assert.AreEqual(2, viewModel.VideoCodecs.Count, "AV1 in software is too slow for a screen");
                Assert.IsTrue(viewModel.ShowSoftwareEncoderWarning);
            }, s => s.AdvancedSettings = true);
        }

        [TestMethod]
        public void AllDisplays_ChosenEarlier_IsNotMissing_WithOneDisplay()
            => With((settings, viewModel, recording) => Assert.IsFalse(viewModel.IsCaptureTargetMissing),
                s => s.CaptureTarget = CaptureTarget.AllDisplays);

        [TestMethod]
        public void OpenFolder_ThatIsGone_SaysSo()
        {
            using var temp = new TempDirectory();
            using var store = new SettingsStore(temp.Path);
            StaRunner.Run(() =>
            {
                var dialogs = new FakeUpdateDialogs();
                using var recording = new RecordingService(store.Settings, dialogs, new CaptureExclusionService());
                using var viewModel = new SettingsViewModel(store, recording, dialogs);

                store.Settings.RecordDirectory = temp.Path;
                viewModel.OpenRecordDirectoryCommand.Execute(null);
                Assert.AreEqual(1, dialogs.OpenedFolders.Count);

                store.Settings.RecordDirectory = temp.File("gone");
                viewModel.OpenRecordDirectoryCommand.Execute(null);
                Assert.AreEqual(1, dialogs.OpenedFolders.Count);
                CollectionAssert.AreEqual(new[] { Properties.Resources.RecordingPathDoesNotExist }, dialogs.Errors);
            });
        }

        private static void Found(RecordingService recording, bool av1)
        {
            typeof(HardwareEncoders).GetField("_usable", BindingFlags.NonPublic | BindingFlags.Static)
                .SetValue(null, new[,] { { true, false, false }, { true, false, false }, { av1, false, false } });
            recording.IsHardwareDetected = true;
        }

        [TestMethod]
        public void Av1_StaysChosen_WhileTheEncodersAreNotProbedYet()
        {
            With((settings, viewModel, recording) =>
            {
                Assert.AreEqual(VideoCodec.Av1, settings.VideoCodec, "not offered yet is no reason to forget it");
                Assert.AreEqual(VideoCodec.H264, viewModel.SelectedVideoCodec);

                Found(recording, av1: true);

                Assert.AreEqual(VideoCodec.Av1, viewModel.SelectedVideoCodec);
                Assert.AreEqual(VideoCodec.Av1, settings.VideoCodec);
            }, s => { s.AdvancedSettings = true; s.VideoCodec = VideoCodec.Av1; });
        }

        [TestMethod]
        public void Av1_WithoutAnEncoderForIt_RecordsH264_AndStaysStored()
        {
            With((settings, viewModel, recording) =>
            {
                Found(recording, av1: false);

                Assert.AreEqual(VideoCodec.H264, viewModel.SelectedVideoCodec);
                Assert.AreEqual(VideoCodec.H264, RecordingRequestBuilder.EffectiveVideoCodec(settings, av1Usable: false));
                Assert.IsFalse(viewModel.ShowSoftwareEncoderWarning, "H.264 has an encoder, and H.264 is what is used");
                Assert.AreEqual(VideoCodec.Av1, settings.VideoCodec);
            }, s => { s.AdvancedSettings = true; s.VideoCodec = VideoCodec.Av1; });
        }

        [TestMethod]
        public void H265_IsNotOfferedForAvi_AndComesBackWithTheFormat()
        {
            With((settings, viewModel, recording) =>
            {
                settings.RecordFormat = "avi";

                CollectionAssert.AreEqual(new[] { VideoCodec.H264 }, viewModel.VideoCodecs.Select(c => c.Value).ToArray());
                Assert.AreEqual(VideoCodec.H264, viewModel.SelectedVideoCodec);
                Assert.AreEqual(VideoCodec.H264, RecordingRequestBuilder.EffectiveVideoCodec(settings));

                settings.RecordFormat = "mp4";
                Assert.AreEqual(VideoCodec.H265, viewModel.SelectedVideoCodec);
            }, s => { s.AdvancedSettings = true; s.VideoCodec = VideoCodec.H265; });
        }

        private static ComboBox DeviceBox(SettingsViewModel viewModel, string list, string selected)
        {
            // As in the flyout.
            var box = new ComboBox { DisplayMemberPath = "Name", SelectedValuePath = "Id", DataContext = viewModel };
            box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(list));
            box.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, new Binding(selected) { Mode = BindingMode.TwoWay });
            return box;
        }

        [TestMethod]
        public void ChosenAudioDevices_SurviveTheListsBeingRebuilt()
        {
            With((settings, viewModel, recording) =>
            {
                AudioDeviceInfo[] Devices() => new[] { new AudioDeviceInfo(string.Empty, "System default"), new AudioDeviceInfo("{x}", "Headset") };
                viewModel.AudioOutputDevices = Devices();
                viewModel.AudioInputDevices = Devices();
                ComboBox output = DeviceBox(viewModel, nameof(viewModel.AudioOutputDevices), nameof(viewModel.SelectedSystemAudioDevice));
                ComboBox input = DeviceBox(viewModel, nameof(viewModel.AudioInputDevices), nameof(viewModel.SelectedMicrophoneDevice));
                StaRunner.PumpUntilIdle();
                Assert.AreEqual("{x}", output.SelectedValue, "control: the box shows the choice");

                viewModel.Refresh(); // the flyout opens again: new lists, without the made-up device
                StaRunner.PumpUntilIdle();
                Assert.AreEqual("{x}", settings.SystemAudioDevice);
                Assert.AreEqual("{x}", settings.MicrophoneDevice);

                output.SelectedValue = string.Empty; // the user picks "System default"
                input.SelectedValue = string.Empty;
                Assert.AreEqual(string.Empty, settings.SystemAudioDevice);
                Assert.AreEqual(string.Empty, settings.MicrophoneDevice);
            }, s => { s.SystemAudioDevice = "{x}"; s.MicrophoneDevice = "{x}"; });
        }

        [TestMethod]
        public void Flyout_BindsTheDevicesThroughTheViewModel()
        {
            string xaml = System.IO.File.ReadAllText(System.IO.Path.Combine(RepositoryPaths.AppProject, "Views", "SettingsFlyout.xaml"));

            StringAssert.Contains(xaml, "{Binding SelectedSystemAudioDevice, Mode=TwoWay}");
            StringAssert.Contains(xaml, "{Binding SelectedMicrophoneDevice, Mode=TwoWay}");
            Assert.IsFalse(xaml.Contains("Settings.SystemAudioDevice") || xaml.Contains("Settings.MicrophoneDevice"));
        }
    }
}
