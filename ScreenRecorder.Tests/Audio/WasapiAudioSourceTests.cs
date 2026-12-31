using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AudioSource;
using ScreenRecorder.Encoder;
using ScreenRecorder.Tests.Support;

namespace ScreenRecorder.Tests.Audio
{
    /// <summary>
    /// The real audio source and recorder, fed by hand: no device is opened (a capture that
    /// already has its notifier returns from Start at once).
    /// </summary>
    [TestClass]
    [TestCategory("Integration")]
    public sealed class WasapiAudioSourceTests : RecorderTestBase
    {
        private static FieldInfo Field(object o, string name)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo field = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                if (field != null)
                    return field;
            }

            throw new MissingFieldException(o.GetType().Name, name);
        }

        private static object Get(object o, string name) => Field(o, name).GetValue(o);

        private static void Set(object o, string name, object value) => Field(o, name).SetValue(o, value);

        private static object WithoutDevice(object channel)
        {
            object capture = Get(channel, "Capture");
            Set(capture, "_notify", RuntimeHelpers.GetUninitializedObject(typeof(WasapiNotify)));
            return capture;
        }

        private static void ForgetNotifier(object capture) => Set(capture, "_notify", null);

        [TestMethod, Timeout(60_000)]
        public void FormatChangesToAndFromManyChannels_SoundKeepsComing()
        {
            using var recorder = new Recorder(PathFor("a.m4a"), "ipod", null, StereoAudio());
            using var source = new WasapiAudioSource(new AudioSourceOptions { CaptureSystemAudio = true }, recorder);
            object channel = Get(source, "_loopback");
            object capture = Get(channel, "Capture");
            var timeline = (SourceTimeline)Get(channel, "Timeline");
            var deliver = (Action<float[], int, long>)Get(capture, "DataReady");
            Set(capture, "_sampleRate", 48000);

            // Back to stereo at the end: a resampler disposed on the way must not be used again.
            foreach (int channels in new[] { 2, 9, 32, 8, 18, 2 })
            {
                Set(capture, "_channels", channels);
                int before = timeline.AvailableFrames;
                deliver(Enumerable.Repeat(0.01f, 960 * channels).ToArray(), 960, 0);
                Assert.IsTrue(timeline.AvailableFrames > before, $"{channels} channels: no sound arrived");
            }
        }

        [TestMethod]
        public void FoldToStereo_EveryChannelIsHeard()
        {
            float[] source = { 1, 2, 4, 8, 16, /* next frame */ 0, 1, 0, 0, 0 };
            var target = new float[4];

            WasapiAudioSource.FoldToStereo(source, target, frames: 2, channels: 5);

            CollectionAssert.AreEqual(new float[] { 21, 10, 0, 1 }, target);
        }

        [TestMethod, Timeout(60_000)]
        [DataRow(0)]
        [DataRow(300)]
        public void SystemSoundPlays_WhileTheMicrophoneOpens_NoHoleAfterItBegan(int microphoneOpenMs)
        {
            const int loopbackOpenMs = 40;
            string path = PathFor("a.m4a");
            using var recorder = new Recorder(path, "ipod", null, StereoAudio());
            recorder.Start();
            var source = new WasapiAudioSource(new AudioSourceOptions { CaptureSystemAudio = true, CaptureMicrophone = true }, recorder);
            object loopback = WithoutDevice(Get(source, "_loopback")), microphone = WithoutDevice(Get(source, "_mic"));
            Set(loopback, "_sampleRate", 48000);
            Set(loopback, "_channels", 2);
            var deliver = (Action<float[], int, long>)Get(loopback, "DataReady");

            object microphoneGate = Get(microphone, "_initGate");
            using var held = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            bool stop = false;
            long t0 = 0;

            // Holding its gate keeps the microphone's Start waiting, as a slow device does.
            var opener = new Thread(() =>
            {
                lock (microphoneGate)
                {
                    held.Set();
                    go.Wait();
                    while (Stopwatch.GetElapsedTime(t0).TotalMilliseconds < loopbackOpenMs + microphoneOpenMs)
                        Thread.Sleep(1);
                }
            });

            // A tone that plays all the time, in 10 ms packets, each delivered when it is complete.
            var feeder = new Thread(() =>
            {
                var sine = new SinePcm(48000, 2);
                var block = new float[960];
                go.Wait();
                for (int i = 1; !Volatile.Read(ref stop); i++)
                {
                    while (Stopwatch.GetElapsedTime(t0).TotalMilliseconds < loopbackOpenMs + i * 10)
                        Thread.Sleep(1);
                    sine.Fill(block, 480);
                    deliver(block, 480, 0);
                }
            }) { Priority = ThreadPriority.AboveNormal };

            opener.Start();
            held.Wait();
            feeder.Start();
            t0 = Stopwatch.GetTimestamp();
            go.Set();
            source.Start(t0);
            Thread.Sleep(1200);
            source.Stop();
            string buffers = source.DescribeBuffers();
            Volatile.Write(ref stop, true);
            feeder.Join();
            opener.Join();
            ForgetNotifier(loopback);
            ForgetNotifier(microphone);
            source.Dispose();
            recorder.Stop();

            List<float> samples = MediaProbe.ReadFirstChannel(path);
            var loud = new List<bool>();
            for (int i = 0; i + 240 <= samples.Count; i += 240) // 5 ms windows
                loud.Add(Math.Sqrt(samples.Skip(i).Take(240).Sum(v => (double)v * v) / 240) > 0.05);

            int first = loud.IndexOf(true), last = loud.LastIndexOf(true);
            Assert.IsTrue(first >= 0, "no sound at all");
            int silent = loud.Skip(first).Take(last - first).Count(l => !l);
            Assert.AreEqual(0, silent, $"{silent * 5} ms of silence after the sound began at {first * 5} ms; {buffers}");
        }

        [TestMethod]
        [DataRow("mic", null, "mic", true)]      // chosen, plugged in only now
        [DataRow("mic", "mic", "mic", true)]
        [DataRow("default", "default", null, true)]
        [DataRow("other", null, "mic", false)]
        [DataRow("other", "default", null, false)]
        [DataRow(null, null, null, false)]
        public void IsOurDevice(string changed, string opened, string chosen, bool expected)
            => Assert.AreEqual(expected, WasapiCaptureBase.IsOurDevice(changed, opened, chosen));
    }
}
