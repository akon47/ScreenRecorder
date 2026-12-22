using System;
using System.Diagnostics;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using ScreenRecorder.AudioSource;

namespace ScreenRecorder.Tests.Audio
{
    [TestClass]
    public sealed class DelayedRetryTests
    {
        private const int WaitMs = 5000;

        [TestMethod]
        public void Schedule_RunsTheActionOnce_NotBeforeTheDelay()
        {
            int runs = 0;
            using var ran = new ManualResetEventSlim();
            using var retry = new DelayedRetry(() =>
            {
                Interlocked.Increment(ref runs);
                ran.Set();
            });

            var watch = Stopwatch.StartNew();
            retry.Schedule(150);
            Assert.IsTrue(retry.IsPending);

            Assert.IsTrue(ran.Wait(WaitMs), "the action never ran");
            Assert.IsTrue(watch.ElapsedMilliseconds >= 130, $"ran after only {watch.ElapsedMilliseconds} ms");
            Assert.IsFalse(retry.IsPending);

            Thread.Sleep(300);
            Assert.AreEqual(1, runs, "a single schedule runs the action a single time");
        }

        [TestMethod]
        public void Cancel_DropsTheWaitingRun()
        {
            int runs = 0;
            using var retry = new DelayedRetry(() => Interlocked.Increment(ref runs));

            retry.Schedule(100);
            retry.Cancel();
            Assert.IsFalse(retry.IsPending);

            Thread.Sleep(400);
            Assert.AreEqual(0, runs);
        }

        [TestMethod]
        public void SchedulingAgain_ReplacesTheWaitingRun()
        {
            int runs = 0;
            using var ran = new ManualResetEventSlim();
            using var retry = new DelayedRetry(() =>
            {
                Interlocked.Increment(ref runs);
                ran.Set();
            });

            // A device that keeps failing asks again and again: still one run, at the last delay.
            for (int i = 0; i < 20; i++)
                retry.Schedule(200);

            Assert.IsTrue(ran.Wait(WaitMs));
            Thread.Sleep(400);
            Assert.AreEqual(1, runs);
        }

        [TestMethod]
        public void Dispose_DropsTheWaitingRun_AndLaterSchedulesDoNothing()
        {
            int runs = 0;
            var retry = new DelayedRetry(() => Interlocked.Increment(ref runs));

            retry.Schedule(100);
            retry.Dispose();
            retry.Schedule(10);
            retry.Cancel();
            retry.Dispose();

            Thread.Sleep(400);
            Assert.AreEqual(0, runs);
            Assert.IsFalse(retry.IsPending);
        }

        [TestMethod]
        public void AFailingAction_IsContained_AndTheRetryStaysUsable()
        {
            int runs = 0;
            using var second = new ManualResetEventSlim();
            using var retry = new DelayedRetry(() =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                    throw new InvalidOperationException("device still busy");
                second.Set();
            });

            retry.Schedule(10);
            RecorderWait(() => Volatile.Read(ref runs) == 1);

            retry.Schedule(10);
            Assert.IsTrue(second.Wait(WaitMs), "the retry no longer runs after a failed action");
        }

        private static void RecorderWait(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > WaitMs)
                    Assert.Fail("Timed out.");
                Thread.Sleep(5);
            }
        }
    }

    /// <summary>
    /// A capture that cannot be started is tried again later instead of staying silent for the
    /// rest of the recording. Needs a real playback device (none on build agents).
    /// </summary>
    [TestClass]
    [TestCategory("Hardware")]
    public sealed class WasapiCaptureRetryTests
    {
        /// <summary>Loopback capture whose first attempts to open the device fail.</summary>
        private sealed class FlakyLoopback : WasapiCaptureBase
        {
            private int _failuresLeft;
            public int Attempts;

            public FlakyLoopback(int failures) : base(DataFlow.Render, useDefaultDevice: true, deviceId: null)
            {
                _failuresLeft = failures;
            }

            protected override int StartRetryDelayMilliseconds => 100;

            protected override WasapiCapture CreateCapture(MMDevice device)
            {
                Interlocked.Increment(ref Attempts);
                if (Interlocked.Decrement(ref _failuresLeft) >= 0)
                    throw new InvalidOperationException("device busy");

                return new WasapiLoopbackCapture(device);
            }
        }

        private static void RequirePlaybackDevice()
        {
            using var devices = new MMDeviceEnumerator();
            if (!devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                Assert.Inconclusive("No playback device on this machine.");
        }

        [TestMethod, Timeout(30_000)]
        public void StartFailure_IsRetried_UntilTheCaptureRuns()
        {
            RequirePlaybackDevice();

            using var capture = new FlakyLoopback(failures: 2);
            capture.Start();
            Assert.IsFalse(capture.IsActive, "the first attempt was made to fail");

            var watch = Stopwatch.StartNew();
            while (!capture.IsActive && watch.ElapsedMilliseconds < 10_000)
                Thread.Sleep(20);

            Assert.IsTrue(capture.IsActive, "the capture never came up after its start failed");
            Assert.AreEqual(3, capture.Attempts);
        }

        [TestMethod, Timeout(30_000)]
        public void Dispose_StopsRetrying()
        {
            RequirePlaybackDevice();

            var capture = new FlakyLoopback(failures: int.MaxValue);
            capture.Start();
            capture.Dispose();

            int attempts = capture.Attempts;
            Thread.Sleep(500);
            Assert.AreEqual(attempts, capture.Attempts, "a disposed capture must not be reopened");
            Assert.IsFalse(capture.IsActive);
        }
    }
}
