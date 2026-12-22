using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.DirectX;

namespace ScreenRecorder.Tests.DirectX
{
    /// <summary>The capture device itself. Needs a GPU.</summary>
    [TestClass]
    [TestCategory("Hardware")]
    public sealed class Direct3D11DeviceTests
    {
        /// <summary>
        /// The recording's device asks the GPU scheduler for priority, so that converting the
        /// captured picture does not wait behind a program that keeps the GPU busy.
        /// </summary>
        [TestMethod]
        public void NewDevice_RunsAboveNormalGpuPriority()
        {
            Direct3D11Device device;
            try
            {
                device = new Direct3D11Device();
            }
            catch (Exception ex)
            {
                Assert.Inconclusive("No Direct3D 11 device on this machine: " + ex.Message);
                return;
            }

            using (device)
            {
                Assert.IsTrue(Direct3D11Device.GpuThreadPriority > 0 && Direct3D11Device.GpuThreadPriority <= 7);
                Assert.AreEqual(Direct3D11Device.GpuThreadPriority, device.GetGpuThreadPriority());
            }
        }
    }
}
