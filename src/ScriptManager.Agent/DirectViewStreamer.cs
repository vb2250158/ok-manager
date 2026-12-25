using System.Diagnostics;
using System.Runtime.InteropServices;
using ScriptManager.Win32;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ScriptManager.Agent;

/// <summary>
/// Direct view: captures this session's display with Windows.Graphics.Capture at the session's full frame rate
/// and copies each frame into the host's <see cref="ChildSessionFrameBuffer"/>, for the preview to draw instead of
/// the Remote Desktop picture.
/// </summary>
/// <remarks>
/// Frames are copied on the GPU into one of three CPU-readable textures as they arrive; a worker thread maps the
/// newest one as soon as the GPU has finished the copy and writes it to shared memory, so a slow copy never holds
/// up capture and a still screen still gets its last frame delivered.
/// </remarks>
internal sealed unsafe class DirectViewStreamer : IDisposable
{
    private const int StagingCount = 3;

    private readonly Action<string> _log;
    private readonly ChildSessionFrameBuffer? _buffer; // null: only count frames (FPS display)
    private long _framesCaptured;
    private readonly nint _device;
    private readonly nint _context;
    private readonly IDirect3DDevice _winrtDevice;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly object _gpuLock = new();
    private readonly nint[] _staging = new nint[StagingCount];
    private readonly int[] _stagingWidth = new int[StagingCount];
    private readonly int[] _stagingHeight = new int[StagingCount];
    private readonly AutoResetEvent _pendingSignal = new(false);
    private readonly Thread _worker;
    private volatile bool _stopping;
    private int _pending = -1;  // staging index copied and waiting to be read, or -1
    private int _reading = -1;  // staging index the worker is reading, or -1
    private int _poolWidth;
    private int _poolHeight;
    private bool _reportedTooLarge;
    private long _published;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private nint _monitor;
    /// <summary>The GPU this capture runs on: the one that drives the session's display (null if not found).</summary>
    public string? AdapterName { get; private set; }

    /// <summary>The GPU that drives the session's display, or null when it cannot be told.</summary>
    public static string? GetDisplayAdapterName()
    {
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(in iid, out var factory) < 0) return null;
        try
        {
            var name = FindDisplayAdapter(factory, DirectViewMonitor.Primary, out var adapter, out _);
            if (adapter != 0) Marshal.Release(adapter);
            return name;
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    /// <summary>The name of the GPU with this LUID, or null when none has it.</summary>
    public static string? GetAdapterNameByLuid(long luid)
    {
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(in iid, out var factory) < 0) return null;
        try
        {
            for (uint a = 0; ; a++)
            {
                nint adapter;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(void***)factory)[12])(factory, a, &adapter) < 0)
                    return null;
                AdapterDesc1 desc;
                var hr = ((delegate* unmanaged[Stdcall]<nint, AdapterDesc1*, int>)(*(void***)adapter)[10])(adapter, &desc);
                Marshal.Release(adapter);
                if (hr >= 0 && (desc.LuidLow | ((long)desc.LuidHigh << 32)) == luid)
                    return new string(desc.Description);
            }
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    private nint _factory;     // IDXGIFactory1 from the start; IsCurrent turns false when the GPUs or displays change
    private Timer? _watchdog;
    private readonly object _watchLock = new();
    private int _lostRaised;
    private DirectViewWatchdog? _frameWatchdog;
    private (int X, int Y) _watchCursor;

    /// <summary>
    /// The capture stopped working and should be started again (the reason, for the log). Windows re-creates the
    /// session's display some seconds after sign-in; a capture of the old display then gets no more frames, and the
    /// preview would keep showing its last (black, sign-in) frame. Raised once, on a worker thread.
    /// </summary>
    public event Action<string>? Lost;

    private DirectViewStreamer(Action<string> log, ChildSessionFrameBuffer? buffer, nint device, nint context,
        IDirect3DDevice winrtDevice, Direct3D11CaptureFramePool pool, GraphicsCaptureSession session, int width, int height)
    {
        _log = log;
        _buffer = buffer;
        _device = device;
        _context = context;
        _winrtDevice = winrtDevice;
        _pool = pool;
        _session = session;
        _poolWidth = width;
        _poolHeight = height;
        _worker = new Thread(ReadLoop) { IsBackground = true, Name = "DirectView-Readback", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Frames Windows delivered so far: the frames this session drew, for the FPS display.</summary>
    public long FramesCaptured => Interlocked.Read(ref _framesCaptured);

    /// <summary>Starts only counting the session's frames, for the FPS display, without copying them anywhere.</summary>
    public static DirectViewStreamer StartCounting(Action<string> log) => Start(null, log);

    /// <summary>
    /// Starts capturing the primary display into the buffer named <paramref name="streamName"/>, or only counting
    /// frames when it is null.
    /// </summary>
    public static DirectViewStreamer Start(string? streamName, Action<string> log, bool allowStallRestart = true)
    {
        if (!GraphicsCaptureSession.IsSupported())
            throw new NotSupportedException("Windows.Graphics.Capture is not supported in this session.");

        var buffer = streamName is null ? null : ChildSessionFrameBuffer.Open(streamName);
        nint device = 0, context = 0, factory = 0, adapter = 0;
        DirectViewStreamer? streamer = null;
        try
        {
            // The device goes on the GPU that drives the session's display: Windows can move that display to another
            // GPU (seconds after sign-in), and frames of a display on another GPU come out black.
            var monitor = DirectViewMonitor.Primary;
            if (monitor == 0)
                throw new InvalidOperationException("子会话主显示器尚未就绪。");
            var iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            Check(CreateDXGIFactory1(in iidFactory1, out factory), "CreateDXGIFactory1");
            var adapterName = FindDisplayAdapter(factory, monitor, out adapter, out _);
            // BGRA support. With an adapter the driver type must be "unknown" (0); without one, hardware (1).
            Check(D3D11CreateDevice(adapter, adapter != 0 ? 0 : 1, 0, 0x20, 0, 0, 7, out device, out _, out context), "D3D11CreateDevice");
            var iidDxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Check(Marshal.QueryInterface(device, in iidDxgiDevice, out var dxgiDevice), "QueryInterface(IDXGIDevice)");
            IDirect3DDevice winrtDevice;
            try
            {
                Check(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable), "CreateDirect3D11DeviceFromDXGIDevice");
                winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                Marshal.Release(inspectable);
            }
            finally
            {
                Marshal.Release(dxgiDevice);
            }

            var item = CreateItemForMonitor(monitor);
            var size = item.Size;
            var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            var session = pool.CreateCaptureSession(item);
            streamer = new DirectViewStreamer(log, buffer, device, context, winrtDevice, pool, session, size.Width, size.Height);
            if (buffer is not null) streamer._frameWatchdog = new DirectViewWatchdog(allowStallRestart);
            streamer._monitor = monitor;
            streamer._factory = factory;
            streamer.AdapterName = adapterName;
            factory = 0; // the streamer owns it now
            if (adapter != 0) { Marshal.Release(adapter); adapter = 0; }
            streamer.Configure();
            pool.FrameArrived += (p, _) => streamer.OnFrameArrived(p);
            item.Closed += (_, _) => streamer.RaiseLost("显示器已关闭");
            if (buffer is not null) streamer._worker.Start();
            session.StartCapture();
            streamer._watchdog = new Timer(_ => streamer.Watch(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            if (buffer is not null) log($"直连画面已开始：{size.Width}×{size.Height}，显卡：{adapterName ?? "默认"}。");
            return streamer;
        }
        catch
        {
            // StartCapture can fail after the readback worker has started. Stop it before releasing its resources.
            if (streamer is not null)
            {
                streamer.Dispose();
                throw;
            }
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
            if (adapter != 0) Marshal.Release(adapter);
            if (factory != 0) Marshal.Release(factory);
            buffer?.Dispose();
            throw;
        }
    }

    private void Configure()
    {
        // Direct view covers the Remote Desktop control's own picture, which is where it draws the pointer (it hides
        // the real cursor over the session), so the frames carry the cursor. Counting only: no cursor, so moving the
        // mouse does not add frames the session did not draw.
        try { _session.IsCursorCaptureEnabled = _buffer is not null; } catch { /* older Windows: default (on) */ }

        // Not in the 10.0.19041 projection: IGraphicsCaptureSession3.IsBorderRequired and
        // IGraphicsCaptureSession5.MinUpdateInterval (Windows 11 24H2). Without the latter Windows delivers
        // at most about 30 frames a second in a Child Session.
        var abi = ((IWinRTObject)_session).NativeObject.ThisPtr;
        if (TrySetInterfaceProperty(abi, new Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be"), 7, 0) is { } borderError)
            _log($"直连画面：无法关闭捕获边框（{borderError}）。");
        if (TrySetInterfaceProperty(abi, new Guid("67c0ea62-1f85-5061-925a-239be0ac09cb"), 7, 10_000) is { } intervalError)
            _log($"直连画面：此系统不支持设置捕获间隔，帧率可能限制在约 30 FPS（{intervalError}）。");
    }

    /// <summary>Calls a WinRT property setter by vtable slot; returns an error description or null.</summary>
    private static string? TrySetInterfaceProperty(nint abi, Guid iid, int slot, long value)
    {
        if (Marshal.QueryInterface(abi, in iid, out var itf) < 0)
            return "interface not available";
        try
        {
            var hr = ((delegate* unmanaged[Stdcall]<nint, long, int>)(*(void***)itf)[slot])(itf, value);
            return hr < 0 ? $"0x{hr:X8}" : null;
        }
        finally
        {
            Marshal.Release(itf);
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool pool)
    {
        if (_stopping) return;
        using var frame = pool.TryGetNextFrame();
        if (frame is null) return;
        Interlocked.Increment(ref _framesCaptured);
        if (_buffer is null) return;

        var contentWidth = frame.ContentSize.Width;
        var contentHeight = frame.ContentSize.Height;
        if (contentWidth != _poolWidth || contentHeight != _poolHeight)
        {
            // The session resolution changed: new frames come at the new size after the pool is recreated.
            _poolWidth = contentWidth;
            _poolHeight = contentHeight;
            pool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, frame.ContentSize);
            return;
        }

        var texture = GetTexture(frame.Surface);
        try
        {
            lock (_gpuLock)
            {
                var index = 0;
                while (index == _pending || index == _reading) index++;
                if (_staging[index] == 0 || _stagingWidth[index] != contentWidth || _stagingHeight[index] != contentHeight)
                {
                    if (_staging[index] != 0) Marshal.Release(_staging[index]);
                    _staging[index] = CreateStaging(_device, texture);
                    _stagingWidth[index] = contentWidth;
                    _stagingHeight[index] = contentHeight;
                }
                var v = *(void***)_context;
                ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)v[47])(_context, _staging[index], texture); // CopyResource
                ((delegate* unmanaged[Stdcall]<nint, void>)v[111])(_context); // Flush
                _pending = index; // replaces an older frame that was not read yet
            }
        }
        finally
        {
            Marshal.Release(texture);
        }
        _pendingSignal.Set();
    }

    private void ReadLoop()
    {
        const uint D3D11_MAP_READ = 1;
        const uint D3D11_MAP_FLAG_DO_NOT_WAIT = 0x100000;
        const int DXGI_ERROR_WAS_STILL_DRAWING = unchecked((int)0x887A000A);
        var lastReport = _clock.Elapsed;
        long lastPublished = 0;

        while (!_stopping)
        {
            _pendingSignal.WaitOne(250);
            if (_stopping) break;

            int index;
            lock (_gpuLock)
            {
                index = _pending;
                if (index < 0) continue;
                _pending = -1;
                _reading = index;
            }

            try
            {
                MappedSubresource mapped;
                while (true)
                {
                    int hr;
                    lock (_gpuLock)
                    {
                        hr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, MappedSubresource*, int>)(*(void***)_context)[14])(
                            _context, _staging[index], 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &mapped);
                    }
                    if (hr == DXGI_ERROR_WAS_STILL_DRAWING)
                    {
                        if (_stopping) return;
                        Thread.Sleep(0);
                        continue;
                    }
                    Check(hr, "Map");
                    break;
                }

                bool written;
                try
                {
                    written = _buffer!.Write((byte*)mapped.Data, _stagingWidth[index], _stagingHeight[index], (int)mapped.RowPitch);
                }
                finally
                {
                    lock (_gpuLock)
                    {
                        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)(*(void***)_context)[15])(_context, _staging[index], 0); // Unmap
                    }
                }

                if (written)
                {
                    Interlocked.Increment(ref _published);
                }
                else if (!_reportedTooLarge)
                {
                    _reportedTooLarge = true;
                    _log($"直连画面：画面 {_stagingWidth[index]}×{_stagingHeight[index]} 超出共享内存大小，已跳过。");
                }
            }
            catch (Exception ex)
            {
                _log($"直连画面读取失败：{ex.Message}");
                Thread.Sleep(500);
            }
            finally
            {
                lock (_gpuLock) _reading = -1;
            }

            var now = _clock.Elapsed;
            if (now - lastReport >= TimeSpan.FromSeconds(10))
            {
                _log($"直连画面（子会话内）：{(_published - lastPublished) / (now - lastReport).TotalSeconds:F1} FPS。");
                lastReport = now;
                lastPublished = _published;
            }
        }
    }

    /// <summary>
    /// Check the display and successful shared-memory writes once a second. FrameArrived alone doesn't
    /// guarantee the preview received anything, and games can keep the cursor stationary.
    /// </summary>
    private void Watch()
    {
        lock (_watchLock) WatchLocked();
    }

    private void WatchLocked()
    {
        if (_stopping) return;
        try
        {
            if (DirectViewMonitor.Primary != _monitor)
            {
                RaiseLost("显示器已更换");
                return;
            }
            if (!FactoryIsCurrent(_factory))
            {
                // The GPUs or displays changed. Windows re-creates the session's display some seconds after sign-in;
                // a capture from before then keeps delivering frames, but without the desktop (black).
                RaiseLost("显示配置已变化");
                return;
            }
            if (_frameWatchdog is null) return; // FPS counting only
            var moved = GetCursorPos(out var cursor) && (cursor.X, cursor.Y) != _watchCursor;
            _watchCursor = (cursor.X, cursor.Y);
            if (_frameWatchdog.ShouldRestart(Interlocked.Read(ref _published), moved))
                RaiseLost("未能传送新画面");
        }
        catch
        {
            // Checking is best effort.
        }
    }

    private void RaiseLost(string reason)
    {
        if (_stopping || Interlocked.Exchange(ref _lostRaised, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(_ => Lost?.Invoke(reason));
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _watchdog?.Dispose();
        try { _session.Dispose(); } catch { }
        try { _pool.Dispose(); } catch { }
        _pendingSignal.Set();
        if (_worker.IsAlive) _worker.Join(2000);
        lock (_gpuLock)
        {
            for (var i = 0; i < StagingCount; i++)
            {
                if (_staging[i] != 0) Marshal.Release(_staging[i]);
                _staging[i] = 0;
            }
            Marshal.Release(_context);
            Marshal.Release(_device);
            lock (_watchLock)
            {
                if (_factory != 0) Marshal.Release(_factory);
                _factory = 0;
            }
        }
        _buffer?.Dispose();
        _pendingSignal.Dispose();
    }

    // ---- interop ----

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint numLevels, uint sdkVersion, out nint device, out int featureLevel, out nint context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);

    private static bool FactoryIsCurrent(nint factory) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)(*(void***)factory)[13])(factory) != 0; // IDXGIFactory1.IsCurrent

    /// <summary>
    /// The GPU whose outputs include <paramref name="monitor"/> (its name, an AddRef'd IDXGIAdapter1 and its LUID),
    /// or null, 0 and 0 when none does.
    /// </summary>
    private static string? FindDisplayAdapter(nint factory, nint monitor, out nint adapter, out long luid)
    {
        adapter = 0;
        luid = 0;
        for (uint a = 0; ; a++)
        {
            nint candidate;
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(void***)factory)[12])(factory, a, &candidate) < 0)
                return null; // EnumAdapters1: no more adapters
            var found = false;
            for (uint o = 0; !found; o++)
            {
                nint output;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(void***)candidate)[7])(candidate, o, &output) < 0)
                    break; // EnumOutputs: no more outputs
                OutputDesc desc;
                if (((delegate* unmanaged[Stdcall]<nint, OutputDesc*, int>)(*(void***)output)[7])(output, &desc) >= 0
                    && desc.Monitor == monitor)
                    found = true;
                Marshal.Release(output);
            }
            if (found)
            {
                AdapterDesc1 desc;
                ((delegate* unmanaged[Stdcall]<nint, AdapterDesc1*, int>)(*(void***)candidate)[10])(candidate, &desc); // GetDesc1
                adapter = candidate;
                luid = desc.LuidLow | ((long)desc.LuidHigh << 32);
                return new string(desc.Description);
            }
            Marshal.Release(candidate);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDesc
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public nint Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"{what} failed (0x{hr:X8}).");
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow([In] nint window, [In] ref Guid iid);
        nint CreateForMonitor([In] nint monitor, [In] ref Guid iid);
    }

    private static GraphicsCaptureItem CreateItemForMonitor(nint monitor)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
        var ptr = interop.CreateForMonitor(monitor, ref iid);
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        nint GetInterface([In] ref Guid iid);
    }

    private static nint GetTexture(IDirect3DSurface surface)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();
        var iid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D
        return access.GetInterface(ref iid);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public nint Data;
        public uint RowPitch, DepthPitch;
    }

    private static nint CreateStaging(nint device, nint texture)
    {
        Texture2DDesc desc;
        ((delegate* unmanaged[Stdcall]<nint, Texture2DDesc*, void>)(*(void***)texture)[10])(texture, &desc); // GetDesc
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.SampleCount = 1;
        desc.SampleQuality = 0;
        desc.Usage = 3;               // D3D11_USAGE_STAGING
        desc.BindFlags = 0;
        desc.CPUAccessFlags = 0x20000; // D3D11_CPU_ACCESS_READ
        desc.MiscFlags = 0;
        nint staging;
        Check(((delegate* unmanaged[Stdcall]<nint, Texture2DDesc*, nint, nint*, int>)(*(void***)device)[5])(device, &desc, 0, &staging), "CreateTexture2D");
        return staging;
    }
}
