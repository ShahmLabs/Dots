using System.Runtime.InteropServices;

sealed class GpuMeter : IDisposable
{
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo info);
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    struct MemoryInfo { public ulong Total, Free, Used; }
    readonly bool initialized;
    readonly IntPtr device;
    public int? FreeVramMiB => device != IntPtr.Zero && nvmlDeviceGetMemoryInfo(device, out var info) == 0
        ? (int)(info.Free >> 20) : null;

    public GpuMeter()
    {
        try
        {
            initialized = nvmlInit_v2() == 0;
            if (initialized && nvmlDeviceGetHandleByIndex_v2(0, out var handle) == 0) device = handle;
        }
        catch (DllNotFoundException) { } // NVIDIA driver absent
    }
    public void Dispose()
    {
        if (initialized) nvmlShutdown();
    }
}
