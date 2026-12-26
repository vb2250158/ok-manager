using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Win32;

/// <summary>
/// Screenshots top-level windows of the current session with PrintWindow (works while the window is
/// covered; DirectX games need PW_RENDERFULLCONTENT), falling back to copying the screen area.
/// </summary>
public sealed partial class WindowCapturer : IWindowCapturer
{
    private const int MaxImageWidth = 1280;
    private const long JpegQuality = 72;
    private const int MinWindowSide = 120;

    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> processIds, GameWindowSpec? exclude, string jpegPath)
    {
        if (processIds.Count == 0) return null;
        var ids = processIds as ISet<int> ?? new HashSet<int>(processIds);
        var window = FindLargestWindow(w => ids.Contains(w.ProcessId) && !(exclude?.Matches(w.ProcessName, w.Title) ?? false));
        return window is null ? null : Capture(window, jpegPath, out _);
    }

    public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string jpegPath)
    {
        var window = FindLargestWindow(w => spec.Matches(w.ProcessName, w.Title), requireUnique: true);
        return window is null ? null : Capture(window, jpegPath, out _);
    }

    public WindowCaptureResult? CaptureBoundWindow(GameWindowSpec spec, CaptureWindowIdentity identity, string jpegPath)
        => CaptureBoundSample(spec, identity, jpegPath, out _);

    public WindowCaptureResult? CaptureBoundSample(GameWindowSpec spec, CaptureWindowIdentity identity, string jpegPath, out bool noPixels)
    {
        noPixels = false;
        var window = FindLargestWindow(w => w.Handle == identity.Handle && w.ProcessId == identity.ProcessId &&
            spec.Matches(w.ProcessName, w.Title));
        return window is null ? null : Capture(window, jpegPath, out noPixels, identity);
    }

    private sealed record WindowInfo(IntPtr Handle, int ProcessId, string Title, int Width, int Height)
    {
        private string? _processName;
        public string? ProcessName => _processName ??= GetProcessName(ProcessId);
    }

    private static WindowInfo? FindLargestWindow(Func<WindowInfo, bool> predicate, bool requireUnique = false)
    {
        var previous = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            WindowInfo? best = null;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return true;
                if (!GetClientRect(hwnd, out var rect)) return true;
                var width = rect.Right - rect.Left;
                var height = rect.Bottom - rect.Top;
                if (width < MinWindowSide || height < MinWindowSide) return true;

                GetWindowThreadProcessId(hwnd, out var pid);
                var info = new WindowInfo(hwnd, (int)pid, GetTitle(hwnd), width, height);
                if (!predicate(info)) return true;
                if (requireUnique && best != null)
                {
                    best = null;
                    return false;
                }
                if (best is null || width * height > best.Width * best.Height)
                    best = info;
                return true;
            }, IntPtr.Zero);
            return best;
        }
        finally
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
    }

    private static WindowCaptureResult? Capture(WindowInfo window, string jpegPath, out bool noPixels, CaptureWindowIdentity? identity = null)
    {
        noPixels = false;
        var previous = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            if (!SameWindow(window, identity) || IsSensitiveTitle(window.Title) || !GetClientRect(window.Handle, out var rect))
                return null;
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width < MinWindowSide || height < MinWindowSide) return null;

            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            var fingerprint = PrintClient(window.Handle, bitmap);
            if (FrameFingerprint.IsBlank(fingerprint) && CanCopyScreen(window, width, height, out var origin))
            {
                // Screen pixels may belong to a different application. Only use this fallback while
                // the same unobstructed client rectangle is in front, both before and after copying.
                try
                {
                    using var g = Graphics.FromImage(bitmap);
                    g.CopyFromScreen(origin.X, origin.Y, 0, 0, new Size(width, height));
                }
                catch (System.ComponentModel.Win32Exception) { return null; }
                if (!CanCopyScreen(window, width, height, out var after) ||
                    origin.X != after.X || origin.Y != after.Y) return null;
                fingerprint = ComputeFingerprint(bitmap);
            }

            if (!SameWindow(window, identity)) return null;
            var title = GetTitle(window.Handle);
            if (IsSensitiveTitle(title)) return null;
            if (FrameFingerprint.IsBlank(fingerprint))
            {
                // A rejected screen copy never grants access to screen pixels. A new attempt
                // starts over with the exact binding, including all visibility and title checks.
                noPixels = identity != null && title == window.Title &&
                    IsWindowVisible(window.Handle) && !IsIconic(window.Handle) && !IsCloaked(window.Handle) &&
                    GetClientRect(window.Handle, out var afterRect) && afterRect.Right == width && afterRect.Bottom == height;
                return null;
            }
            SaveJpeg(bitmap, jpegPath);
            return new WindowCaptureResult(window.Title, width, height, fingerprint);
        }
        finally
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
    }

    private static bool SameWindow(WindowInfo window, CaptureWindowIdentity? identity = null)
    {
        if (GetWindowThreadProcessId(window.Handle, out var pid) == 0 || pid != window.ProcessId) return false;
        if (identity is null) return true;
        try
        {
            using var process = Process.GetProcessById(window.ProcessId);
            return identity.MatchesProcess(process, window.Handle);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    // This identifies explicit authentication titles only. A game can also render a login UI
    // directly in its normal game window without changing its title.
    internal static bool IsSensitiveTitle(string title) => AuthenticationTitle().IsMatch(title);

    [GeneratedRegex(@"登录|登入|登錄|验证码|驗證碼|身份验证|身分驗證|动态码|動態碼|\b(?:log[ -]?in|sign[ -]?in|verification code|one[- ]time (?:password|code)|captcha|otp|2fa)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthenticationTitle();

    private static bool CanCopyScreen(WindowInfo window, int width, int height, out POINT origin)
    {
        origin = default;
        if (GetForegroundWindow() != window.Handle || !SameWindow(window) ||
            !IsWindowVisible(window.Handle) || IsIconic(window.Handle) || IsCloaked(window.Handle) ||
            !GetClientRect(window.Handle, out var client) || client.Right != width || client.Bottom != height ||
            !ClientToScreen(window.Handle, ref origin)) return false;

        var area = new Rectangle(origin.X, origin.Y, width, height);
        var overlays = new List<Rectangle>();
        var clear = false;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == window.Handle)
            {
                clear = true;
                return false;
            }
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var rect)) return false;
            overlays.Add(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
            return true;
        }, IntPtr.Zero);
        return clear && IsUnobstructed(area, Screen.AllScreens.Select(s => s.Bounds), overlays);
    }

    internal static bool IsUnobstructed(Rectangle client, IEnumerable<Rectangle> screens, IEnumerable<Rectangle> inFront)
        => screens.Any(s => s.Contains(client)) && !inFront.Any(client.IntersectsWith);

    private static byte[] PrintClient(IntPtr hwnd, Bitmap bitmap)
    {
        using (var g = Graphics.FromImage(bitmap))
        {
            var hdc = g.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, PW_CLIENTONLY | PW_RENDERFULLCONTENT))
                    PrintWindow(hwnd, hdc, PW_CLIENTONLY);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        return ComputeFingerprint(bitmap);
    }

    private static byte[] ComputeFingerprint(Bitmap source)
    {
        using var small = new Bitmap(FrameFingerprint.Width, FrameFingerprint.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(source, 0, 0, FrameFingerprint.Width, FrameFingerprint.Height);
        }

        var data = small.LockBits(new Rectangle(0, 0, small.Width, small.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            var result = new byte[FrameFingerprint.Width * FrameFingerprint.Height];
            for (var y = 0; y < FrameFingerprint.Height; y++)
            {
                for (var x = 0; x < FrameFingerprint.Width; x++)
                {
                    var i = y * data.Stride + x * 4;
                    // BGRA → luma
                    result[y * FrameFingerprint.Width + x] = (byte)((bytes[i + 2] * 299 + bytes[i + 1] * 587 + bytes[i] * 114) / 1000);
                }
            }
            return result;
        }
        finally
        {
            small.UnlockBits(data);
        }
    }

    private static void SaveJpeg(Bitmap bitmap, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteJpeg(bitmap, path, null);
    }

    /// <summary>Encode a client bitmap with the capture settings, leaving the caller's stream open.</summary>
    public static void EncodeClientJpeg(Bitmap bitmap, Stream destination) => WriteJpeg(bitmap, null, destination);

    private static void WriteJpeg(Bitmap bitmap, string? path, Stream? destination)
    {
        var scale = Math.Min(1.0, (double)MaxImageWidth / bitmap.Width);
        using var output = scale < 1.0
            ? new Bitmap(bitmap, new Size((int)(bitmap.Width * scale), (int)(bitmap.Height * scale)))
            : (Bitmap)bitmap.Clone();

        if (JpegCodec is null)
        {
            if (path is not null) output.Save(path, ImageFormat.Jpeg);
            else output.Save(destination!, ImageFormat.Jpeg);
            return;
        }

        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, JpegQuality);
        if (path is not null) output.Save(path, JpegCodec, parameters);
        else output.Save(destination!, JpegCodec, parameters);
    }

    private static string GetTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return string.Empty;
        var sb = new StringBuilder(length + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string? GetProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName + ".exe";
        }
        catch
        {
            return null;
        }
    }

    private static bool IsCloaked(IntPtr hwnd)
        => DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    private const uint PW_CLIENTONLY = 0x1;
    private const uint PW_RENDERFULLCONTENT = 0x2;
    private const int DWMWA_CLOAKED = 14;
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
