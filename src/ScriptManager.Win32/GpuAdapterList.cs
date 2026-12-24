using System.Runtime.InteropServices;

namespace ScriptManager.Win32;

/// <param name="Name">The adapter's name, e.g. "NVIDIA GeForce RTX 4070 Ti".</param>
/// <param name="AdapterKey">Windows' key for it in per-app GPU preferences, e.g. "10DE&amp;2782&amp;51321462".</param>
public sealed record GpuAdapterInfo(string Name, string AdapterKey);

/// <summary>Lists the machine's hardware GPUs as Windows' Graphics settings offer them.</summary>
public static unsafe class GpuAdapterList
{
    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(Guid* riid, nint* factory);

    public static IReadOnlyList<GpuAdapterInfo> Get()
    {
        var result = new List<GpuAdapterInfo>();
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        nint factory;
        if (CreateDXGIFactory1(&iid, &factory) < 0) return result;
        try
        {
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(void***)factory)[12];
            const int descriptorSize = 512;
            var desc = stackalloc byte[descriptorSize];
            for (uint i = 0; ; i++)
            {
                nint adapter;
                if (enumAdapters1(factory, i, &adapter) < 0) break; // DXGI_ERROR_NOT_FOUND ends the list
                try
                {
                    // DXGI_ADAPTER_DESC1: Description[128], VendorId, DeviceId, SubSysId, Revision,
                    // 3 x SIZE_T memory sizes, LUID, Flags.
                    new Span<byte>(desc, descriptorSize).Clear();
                    var getDesc1 = (delegate* unmanaged[Stdcall]<nint, byte*, int>)(*(void***)adapter)[10];
                    if (getDesc1(adapter, desc) < 0) continue;
                    var vendor = *(uint*)(desc + 256);
                    var device = *(uint*)(desc + 260);
                    var subSys = *(uint*)(desc + 264);
                    var flags = *(uint*)(desc + 256 + 16 + 3 * 8 + 8);
                    if ((flags & 2) != 0) continue; // DXGI_ADAPTER_FLAG_SOFTWARE (Basic Render Driver)
                    var key = $"{vendor:X4}&{device:X4}&{subSys:X8}";
                    if (result.Any(a => a.AdapterKey == key)) continue;
                    result.Add(new GpuAdapterInfo(new string((char*)desc).Trim(), key));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return result;
    }
}
