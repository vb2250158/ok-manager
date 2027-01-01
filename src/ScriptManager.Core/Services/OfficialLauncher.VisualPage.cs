using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ScriptManager.Core.Services;

// Keep only local calibration data. The label has different background colors when hovered.
public sealed record EndfieldPage(int Width, int Height, int Dpi, string RootSha256, string SelectionSha256,
    string StartMaskSha256, byte[] WhiteTitle);

public static partial class OfficialLauncher
{
    internal static bool DesktopIdleForClick(uint now, uint input) => IdleMilliseconds(now, input) >= 4200;

    internal static void CheckLaunchDeadline(CancellationToken token, long? deadline, long now)
    {
        token.ThrowIfCancellationRequested();
        if (deadline.HasValue && now >= deadline.Value) throw new OperationCanceledException(token);
        CheckGameDay();
    }

    internal static bool VisualKeysReleased(Func<int, short> state, bool extended) =>
        state(1) >= 0 && state(2) >= 0 && state(4) >= 0 &&
        (!extended || (state(5) >= 0 && state(6) >= 0 && state(16) >= 0 && state(17) >= 0 &&
            state(18) >= 0 && state(91) >= 0 && state(92) >= 0));

    // A CEF overlay can change without hiding the title or the start label. Recheck
    // the controls after the pointer settles, before reading the final pixels.
    internal sealed class HoverCheck(Func<string?>? controls, Func<long> clock, string stale = "WG_Stale")
    {
        private long? _started;
        private long? _image;
        internal bool Moved { get; set; }
        internal bool Fresh
        {
            get
            {
                var now = clock();
                return (_started == null || now - _started.Value is >= 0 and <= 2500) &&
                    (_image == null || now - _image.Value is >= 0 and <= 750);
            }
        }

        internal string? Read(Func<string?> pixels, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Moved && controls != null)
            {
                _started = clock();
                var issue = controls();
                token.ThrowIfCancellationRequested();
                if (issue != null) return issue;
                if (!Fresh) return Localization.Loc.Get(stale);
                // A slow final ownership check must not revive a stale screenshot.
                _image = clock();
            }
            return pixels();
        }
    }
    internal static bool IsEndfieldPage(EndfieldPage page) =>
        page.Width is >= 880 and <= 4096 && page.Height is >= 500 and <= 2400 && page.Dpi is >= 96 and <= 384 &&
        IsDigest(page.RootSha256) && IsDigest(page.SelectionSha256) && IsDigest(page.StartMaskSha256) &&
        page.WhiteTitle is { Length: 185 } && HasTitleContrast(page.WhiteTitle.Sum(b => BitOperations.PopCount((uint)b)));

    // Both calibration and current sample must contain the light strokes and dark gaps.
    // On the measured title roughly half of the 37 × 40 sample points are white.
    private static bool HasTitleContrast(int white) => white is >= 592 and <= 888;

    // Client coordinates measured at the calibration resolution. A different physical size
    // or DPI needs its own samples. There is no per-monitor scale factor on screen points.
    internal static Rectangle EndfieldAction(EndfieldPage page) =>
        Scale(page, 1588, 954, 130, 51);

    private static Rectangle Scale(EndfieldPage page, int x, int y, int w, int h) =>
        new(x * page.Width / 1968, y * page.Height / 1131, w * page.Width / 1968, h * page.Height / 1131);

    internal static string? CheckEndfieldPixels(EndfieldPage page, int width, int height, int dpi, byte[] bgr)
    {
        if (!IsEndfieldPage(page) || (width, height, dpi) != (page.Width, page.Height, page.Dpi) ||
            bgr.Length != width * height * 3) return Localization.Loc.Get("EF_Size");
        int Index(int x, int y) => (y * width + x) * 3;
        bool Same(Rectangle area, string expected)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (var y = area.Top; y < area.Bottom; y++) hash.AppendData(bgr, Index(area.Left, y), area.Width * 3);
            return Convert.ToHexString(hash.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        if (!Same(Scale(page, 60, 510, 98, 98), page.SelectionSha256))
            return Localization.Loc.Get("EF_Selected");

        // The ad moves underneath the title. Check both white and nonwhite samples in the title stencil.
        int errors = 0, whiteCount = 0;
        for (var i = 0; i < 1480; i++)
        {
            var at = Index((263 + (i % 37) * 4) * width / 1968, (125 + (i / 37) * 4) * height / 1131);
            var white = bgr[at] > 240 && bgr[at + 1] > 240 && bgr[at + 2] > 240;
            if (white) whiteCount++;
            if (white != ((page.WhiteTitle[i / 8] & (128 >> (i % 8))) != 0)) errors++;
        }
        if (!HasTitleContrast(whiteCount) || errors > 74) return Localization.Loc.Get("EF_Selected");

        // Only the inner text region is stable. Its background changes from yellow to
        // pale yellow while the four glyphs stay put. Exclude both flanking controls.
        var area = EndfieldAction(page);
        var mask = new byte[area.Width * area.Height];
        byte Ink(int i) => (byte)(bgr[i] < 110 && bgr[i + 1] < 110 && bgr[i + 2] < 110 ? 1 : 0);
        int yellow = 0, ink = 0, next = 0;
        for (var y = area.Top; y < area.Bottom; y++)
        for (var x = area.Left; x < area.Right; x++)
        {
            var at = Index(x, y);
            if (bgr[at] >= 120 || Math.Abs(bgr[at + 1] - bgr[at + 2]) > 25)
                return Localization.Loc.Get("EF_Start");
            if (bgr[at + 1] > 210 && bgr[at + 2] > 224) yellow++;
            ink += mask[next++] = Ink(at);
        }
        if (yellow * 4 < mask.Length * 3 || ink * 12 < mask.Length ||
            !Convert.ToHexString(SHA256.HashData(mask)).Equals(page.StartMaskSha256, StringComparison.OrdinalIgnoreCase))
            return Localization.Loc.Get("EF_Start");
        // Reject a repeated centre scanline, including a copy with the other background.
        var line = mask.AsSpan(area.Height / 2 * area.Width, area.Width);
        var row = new byte[width];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++) row[x] = Ink(Index(x, y));
            var first = row.AsSpan().IndexOf(line);
            if (first >= 0 && (first != area.X || y != area.Y + area.Height / 2 || row.AsSpan().LastIndexOf(line) != first))
                return Localization.Loc.Get("EF_Start");
        }
        return null;
    }

    internal static bool OwnsSurface(Rectangle client, SilverButton target, Func<int, int, bool> owns)
    {
        if (!client.Contains(new Rectangle(target.X, target.Y, target.Width, target.Height))) return false;
        return OwnsClientGrid(client, owns) && target.OwnsAll(owns);
    }

    private static bool OwnsClientGrid(Rectangle client, Func<int, int, bool> owns)
    {
        if (client.Width < 12 || client.Height < 12) return false;
        for (var x = 0; x <= 10; x++)
        for (var y = 0; y <= 9; y++)
            if (!owns(client.Left + 5 + x * (client.Width - 11) / 10,
                client.Top + 5 + y * (client.Height - 11) / 9)) return false;
        return true;
    }

    // Process-local, transient capture of the verified client area. Only the matcher sees its pixels.
    private static byte[] ReadSurface(Rectangle client)
    {
        using var image = new Bitmap(client.Width, client.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(image))
            g.CopyFromScreen(client.Location, Point.Empty, client.Size);
        return ReadBgr(image);
    }

    internal static byte[] ReadBgr(Bitmap image)
    {
        var pixels = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var stride = image.Width * 3;
            var buffer = new byte[stride * image.Height];
            for (var y = 0; y < image.Height; y++)
                Marshal.Copy(pixels.Scan0 + y * pixels.Stride, buffer, y * stride, stride);
            return buffer;
        }
        finally { image.UnlockBits(pixels); }
    }

    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Rectangle client);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point origin);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int count);

    private sealed class PhysicalPixels : IDisposable
    {
        private readonly nint _previous = SetThreadDpiAwarenessContext(-4);
        internal bool Ready => _previous != 0;
        public void Dispose() { if (Ready) SetThreadDpiAwarenessContext(_previous); }
    }

    private static Observation WaitForEndfield(OfficialLauncherProfile profile)
    {
        var client = FindWindow(profile.ClientPath, profile.ClientTitle, out _);
        return new(client == null ? Step.Wait : Step.Ready, Client: client, Reason: Localization.Loc.Get("EF_Client"));
    }

    private sealed record VisualPage(string Prefix, string WindowClass, string RootSha256, int Width, int Height,
        int Dpi, Rectangle Target, Window Owner, Func<byte[], string?> Match,
        Func<bool>? OwnerValid = null, Func<Rectangle, Func<bool>, Func<bool>, string?>? ControlIssue = null,
        long? Deadline = null, Func<Rectangle?>? DetectedTarget = null);

    private static Observation InspectEndfieldPage(OfficialLauncherProfile profile, Window host,
        EndfieldPage page, CancellationToken token, long? deadline) =>
        InspectVisualPage(profile, host, new("EF", EndfieldWindowClass, page.RootSha256, page.Width, page.Height,
            page.Dpi, EndfieldAction(page), host, pixels =>
                CheckEndfieldPixels(page, page.Width, page.Height, page.Dpi, pixels), Deadline: deadline), token);

    private static Observation InspectVisualPage(OfficialLauncherProfile profile, Window host,
        VisualPage page, CancellationToken token)
    {
        string Message(string key) => Localization.Loc.Get(page.Prefix + "_" + key);
        var hwnd = host.Handle;
        var name = new StringBuilder(80);
        if (!Path.GetFullPath(profile.UiLauncherPath!).Equals(host.Image, StringComparison.OrdinalIgnoreCase) ||
            GetClassName(hwnd, name, name.Capacity) <= 0 || name.ToString() != page.WindowClass)
            return new(Step.Wait, Reason: Message("Window"));

        var last = InputTick();
        bool Foreground() => GetForegroundWindow() == hwnd;
        bool Quiet() => InputTick() == last && VisualKeysReleased(GetAsyncKeyState, page.ControlIssue != null) &&
            IsWindowEnabled(hwnd) && GetLastActivePopup(hwnd) == hwnd;
        bool Valid()
        {
            CheckLaunchDeadline(token, page.Deadline, Environment.TickCount64);
            FindWindow(profile.ClientPath, profile.ClientTitle, out var running);
            return !running && FindWindow(host.Image, null, out _) == host && !IsHungAppWindow(hwnd) &&
                (page.OwnerValid?.Invoke() ?? true) && Quiet();
        }
        void Check()
        {
            if (!Valid()) throw new InvalidOperationException(Message("Changed"));
            CheckLaunchDeadline(token, page.Deadline, Environment.TickCount64);
        }
        void Pin()
        {
            if (!MatchesLauncherDigest(host.Image, profile.UiLauncherSha256) ||
                !MatchesLauncherDigest(profile.LauncherPath, page.RootSha256))
                throw new InvalidOperationException(Message("Version"));
            Check();
        }
        void Pause(int ms) { if (token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested(); }
        if (!DesktopIdleForClick((uint)Environment.TickCount, last) || !Valid())
            return new(Step.Wait, Reason: Message(profile.EndfieldPage != null && IsHungAppWindow(hwnd) ? "Hung" : "Idle"));
        if (!Foreground())
        {
            return new(Step.Select, () =>
            {
                Pin();
                RecoverSilverForeground(Foreground, Check, () => SetForegroundWindow(hwnd),
                    () => ShowWindowAsync(hwnd, 6), () =>
                    {
                        if (IsOriginalOwner(host))
                            ShowWindowAsync(hwnd, !token.IsCancellationRequested && Quiet() &&
                                Environment.TickCount64 < page.Deadline.GetValueOrDefault(long.MaxValue) && MayActivate ? 9 : 4);
                    }, () =>
                    {
                        BringWindowToTop(hwnd);
                        if (page.ControlIssue != null && !Foreground() && Valid())
                        {
                            CheckLaunchDeadline(token, page.Deadline, Environment.TickCount64);
                            SetForegroundWindow(hwnd);
                        }
                    }, Pause, token, Message("Changed"));
            }, Reason: Message("Visible"));
        }

        bool Geometry(out Rectangle rect)
        {
            rect = default;
            var origin = Point.Empty;
            if (!Foreground() || IsIconic(hwnd) || !Valid() || GetDpiForWindow(hwnd) != page.Dpi ||
                !GetClientRect(hwnd, out var size) || (size.Width, size.Height) != (page.Width, page.Height) ||
                !ClientToScreen(hwnd, ref origin)) return false;
            rect = new(origin, size.Size);
            return true;
        }

        using var dpi = new PhysicalPixels();
        if (!dpi.Ready || !Geometry(out var rect)) return new(Step.Wait, Reason: Message("Size"));
        var area = page.Target;
        var target = new SilverButton(profile, host, rect.Left + area.X, rect.Top + area.Y, area.Width, area.Height);
        bool Visible() => Geometry(out var current) && current == rect &&
            OwnsSurface(rect, target, (x, y) => GetAncestor(WindowFromPoint(new(x, y)), 2) == hwnd);
        string? Verify()
        {
            var changed = Message("Visible");
            if (!Visible()) return changed;
            var observed = Environment.TickCount64;
            byte[] pixels;
            try { pixels = ReadSurface(rect); }
            catch (Exception e) when (e is ExternalException or ArgumentException)
            {
                throw new InvalidOperationException(Message("Capture"), e);
            }
            try
            {
                var note = page.Match(pixels);
                return Visible() && Environment.TickCount64 - observed <= 750 ? note : changed;
            }
            finally { Array.Clear(pixels); }
        }

        bool Still() => Foreground() && Quiet() && !IsIconic(hwnd) &&
            Environment.TickCount64 < page.Deadline.GetValueOrDefault(long.MaxValue);
        string? ControlIssue() => page.ControlIssue == null ? null :
            Visible() ? page.ControlIssue(rect, Visible, Still) : Message("Visible");
        if (Verify() is { } reason) return new(Step.Wait, Reason: reason);
        if (page.DetectedTarget != null)
        {
            // The calibrated area only limits the search. Aim at the detected words,
            // and require the same result on every subsequent frame, including hover.
            if (page.DetectedTarget() is not { } hit || !area.Contains(hit) || hit.Width <= 10 || hit.Height <= 10)
                return new(Step.Wait, Reason: Message("Start"));
            target = new(profile, host, rect.X + hit.X, rect.Y + hit.Y, hit.Width, hit.Height);
            if (!Visible()) return new(Step.Wait, Reason: Message("Visible"));
        }
        var stale = page.Prefix + "_Stale";
        return new(Step.Start, () =>
        {
            using var scope = new PhysicalPixels();
            if (!scope.Ready) throw new InvalidOperationException(Message("Changed"));
            Pin();
            var began = Environment.TickCount64;
            void CheckTime()
            {
                token.ThrowIfCancellationRequested();
                if (page.ControlIssue != null && Environment.TickCount64 - began >= 6000)
                    throw new InvalidOperationException(Localization.Loc.Get(stale));
            }
            var hover = new HoverCheck(page.ControlIssue == null ? null : ControlIssue, () => Environment.TickCount64, stale);
            SilverButton? Read()
            {
                if (page.ControlIssue == null) return Verify() == null ? target : null;
                CheckTime();
                // The QQ notice card animates after the ordinary 180 ms hover.
                // Let it settle before both final reads, within the same deadline.
                if (hover.Moved && profile.WeGameVisual?.CheckedTermsSha256 != null)
                {
                    Pause(420);
                    CheckTime();
                }
                var round = Environment.TickCount64;
                if (!hover.Moved && ControlIssue() is { } changed) throw new InvalidOperationException(changed);
                if (hover.Read(Verify, token) is { } problem) throw new InvalidOperationException(problem);
                CheckTime();
                if (Environment.TickCount64 - round >= 2000)
                    throw new InvalidOperationException(Localization.Loc.Get(stale));
                return target;
            }
            ClickVerifiedSilver(target, Read, Pause, (x, y) =>
            {
                if (page.ControlIssue != null) Pin();
                else Check();
                CheckTime();
                if (page.ControlIssue != null && (!Visible() || !Quiet() || !Foreground()))
                    throw new InvalidOperationException(Message("Changed"));
                CheckLaunchDeadline(token, page.Deadline, Environment.TickCount64);
                var before = (uint)Environment.TickCount;
                if (!SetCursorPos(x, y)) throw new InvalidOperationException(Message("Changed"));
                var after = (uint)Environment.TickCount;
                var tick = InputTick();
                if (!IsMoveTick(last, tick, before, after)) throw new InvalidOperationException(Message("Changed"));
                last = tick;
                hover.Moved = true;
            }, () => GetCursorPos(out var pt) ? (pt.X, pt.Y) : (-1, -1), () =>
            {
                if (page.ControlIssue != null) Pin();
                if (!Visible() || !GetCursorPos(out var pt) || (pt.X, pt.Y) != target.Center ||
                    (page.ControlIssue != null && (!Quiet() || !Foreground())))
                    throw new InvalidOperationException(Message("Changed"));
                CheckTime();
                if (!hover.Fresh) throw new InvalidOperationException(Localization.Loc.Get(stale));
                CheckLaunchDeadline(token, page.Deadline, Environment.TickCount64);
                mouse_event(2, 0, 0, 0, 0);
            }, () => mouse_event(4, 0, 0, 0, 0), token, Message("Changed"));
        }, Reason: Message("Client"), LauncherOwner: page.Owner);
    }
}
