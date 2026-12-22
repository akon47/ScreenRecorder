using System;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ScreenRecorder.DirectX
{
    /// <summary>
    /// Thin Vortice D3D11 device wrapper for screen capture. BgraSupport is mandatory for WGC (B8G8R8A8 capture sessions); VideoSupport
    /// is needed so the VideoProcessor (BGRA→NV12) can be queried on all drivers.
    /// </summary>
    public sealed class Direct3D11Device : IDisposable
    {
        /// <summary>
        /// GPU scheduling priority of the recording's devices (range -7..7, 0 = normal). When
        /// the program being recorded keeps the GPU busy — a game — the capture's conversion
        /// and copies otherwise queue up behind it and frames come late.
        /// </summary>
        public const int GpuThreadPriority = 5;

        public ID3D11Device Device { get; }
        public ID3D11DeviceContext Context { get; }
        public FeatureLevel FeatureLevel { get; }

        public Direct3D11Device(IDXGIAdapter adapter = null)
        {
            var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
            var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };

            D3D11.D3D11CreateDevice(
                adapter,
                adapter == null ? DriverType.Hardware : DriverType.Unknown,
                flags,
                levels,
                out ID3D11Device device,
                out FeatureLevel featureLevel,
                out ID3D11DeviceContext context).CheckError();

            Device = device;
            Context = context;
            FeatureLevel = featureLevel;

            // WGC FrameArrived (pool thread) and the paced capture thread share this immediate
            // context. Enable D3D11 internal serialization so concurrent context calls are safe.
            using var multithread = context.QueryInterface<ID3D11Multithread>();
            multithread.SetMultithreadProtected(true);

            RaiseGpuThreadPriority(device);
        }

        /// <summary>Raises a device's GPU scheduling priority; a refusal leaves it at normal.</summary>
        internal static void RaiseGpuThreadPriority(ID3D11Device device)
        {
            try
            {
                using var dxgiDevice = device.QueryInterfaceOrNull<IDXGIDevice>();
                dxgiDevice?.SetGPUThreadPriority(GpuThreadPriority);
            }
            catch
            {
                // Not supported by this driver: capture works at normal priority.
            }
        }

        /// <summary>The device's current GPU scheduling priority (0 when it cannot be read).</summary>
        public int GetGpuThreadPriority()
        {
            try
            {
                using var dxgiDevice = Device.QueryInterfaceOrNull<IDXGIDevice>();
                if (dxgiDevice == null || dxgiDevice.GetGPUThreadPriority(out int priority).Failure)
                    return 0;
                return priority;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>QI the DXGI device for the WGC WinRT device bridge.</summary>
        public IDXGIDevice3 GetDxgiDevice() => Device.QueryInterface<IDXGIDevice3>();

        public void Dispose()
        {
            Context?.Dispose();
            Device?.Dispose();
        }
    }
}
