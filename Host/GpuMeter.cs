using System.Runtime.InteropServices;

// One reusable Windows performance query. Sum process shares of each physical engine.
sealed class GpuMeter : IDisposable
{
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(IntPtr source, IntPtr data, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr data, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    readonly IntPtr query, counter;
    IntPtr buffer;
    uint size;
    public GpuMeter()
    {
        if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out query) == 0)
            PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counter);
    }
    public int Sample()
    {
        if (counter == IntPtr.Zero || PdhCollectQueryData(query) != 0) return 0;
        uint needed = size;
        var status = PdhGetFormattedCounterArrayW(counter, 0x200, ref needed, out var count, buffer);
        if (status == 0x800007D2 && needed < 8 * 1024 * 1024)
        {
            size = needed + 4096;
            buffer = Marshal.ReAllocHGlobal(buffer, (IntPtr)size);
            needed = size;
            status = PdhGetFormattedCounterArrayW(counter, 0x200, ref needed, out count, buffer);
        }
        if (status != 0) return 0;
        var engines = new Dictionary<string, double>();
        for (int i = 0; i < count; i++)
        {
            var item = buffer + 24 * i;
            if (Marshal.ReadInt32(item, 8) is not (0 or 1)) continue;
            double load = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            if (!(load > 0)) continue;
            string key = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
            int start = key.IndexOf("luid_", StringComparison.Ordinal);
            if (start < 0) continue;
            key = key[start..];
            engines[key] = engines.GetValueOrDefault(key) + load;
        }
        return (int)Math.Min(100, engines.Values.DefaultIfEmpty().Max());
    }
    public void Dispose() { if (query != IntPtr.Zero) PdhCloseQuery(query); Marshal.FreeHGlobal(buffer); }
}
