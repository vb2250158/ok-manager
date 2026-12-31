using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;
using ScriptManager.Core.Localization;
using ControlFault = ScriptManager.Core.Services.WeGamePoint.Fault;

namespace ScriptManager.Core.Services;

// Only the measured QQ page at this physical size and DPI has a validated launch target.
public sealed record WeGameVisual(int Width, int Height, int Dpi, string RootSha256, string SelectionSha256,
    string StartMaskSha256, string? CheckedTermsSha256 = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecoverHiddenGameInput { get; init; }
}

public static partial class OfficialLauncher
{
    private static readonly Rectangle WeGameLabel = WeGamePoint.Label;
    internal static readonly Rectangle WeGameAction = new(1528, 980, 120, 40);

    private static bool IsWeGameVisual(WeGameVisual page) =>
        (page.Width, page.Height, page.Dpi) == (1920, 1080, 144) && IsDigest(page.RootSha256) &&
        IsDigest(page.SelectionSha256) && IsDigest(page.StartMaskSha256) &&
        (page.CheckedTermsSha256 == null || IsDigest(page.CheckedTermsSha256));

    internal enum WeGameTerms { Absent, Changed, Verified }
    private static readonly Rectangle TermsCard = new(1360, 640, 470, 282);

    // The only calibrated hover card lists four already checked notices and
    // their checked group. Never select a box, click a link or accept a prompt.
    internal static WeGameTerms CheckWeGameTerms(WeGameVisual page, byte[] bgr)
    {
        if (!IsWeGameVisual(page) || bgr.Length != page.Width * page.Height * 3) return WeGameTerms.Changed;
        int Index(int x, int y) => (y * page.Width + x) * 3;
        bool Yellow(int x, int y)
        {
            int i = Index(x, y);
            return bgr[i + 2] > 215 && bgr[i + 1] > 170 && bgr[i] < 180 && bgr[i + 2] - bgr[i] > 80;
        }
        int checkedBoxes = 0;
        foreach (int top in new[] { 658, 709, 760, 811, 881 })
        {
            int count = 0;
            for (int y = top; y < top + 35; y++)
                for (int x = 1365; x < 1400; x++)
                    if (Yellow(x, y)) count++;
            if (count == 72 && Yellow(1374, top + 13) && Yellow(1379, top + 22) && Yellow(1390, top + 9))
                checkedBoxes++;
        }
        var box = TermsCard;
        if (checkedBoxes == 0)
        {
            int bg = 0, samples = 0;
            for (int y = box.Top; y < box.Bottom; y += 8)
                for (int x = box.Left; x < box.Right; x += 8)
                {
                    int i = Index(x, y);
                    if (bgr[i] == 23 && bgr[i + 1] == 20 && bgr[i + 2] == 19) bg++;
                    samples++;
                }
            // A blank panel or five unchecked boxes must not pass as the original page.
            return bg * 2 > samples ? WeGameTerms.Changed : WeGameTerms.Absent;
        }
        if (checkedBoxes != 5 || page.CheckedTermsSha256 == null) return WeGameTerms.Changed;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = box.Top; y < box.Bottom; y++)
            hash.AppendData(bgr, Index(box.Left, y), box.Width * 3);
        return Convert.ToHexString(hash.GetHashAndReset()).Equals(page.CheckedTermsSha256,
            StringComparison.OrdinalIgnoreCase) ? WeGameTerms.Verified : WeGameTerms.Changed;
    }

    internal static string? CheckWeGamePixels(WeGameVisual page, byte[] bgr) =>
        CheckWeGamePixels(page, bgr, null);

    internal static string? CheckWeGamePixels(WeGameVisual page, byte[] bgr, WeGameOffer? offer)
    {
        if (!IsWeGameVisual(page) || bgr.Length != page.Width * page.Height * 3) return Loc.Get("WG_Size");
        int Index(int x, int y) => (y * page.Width + x) * 3;
        byte[] Mask(Rectangle area, int threshold, bool light = false)
        {
            var mask = new byte[area.Width * area.Height];
            var next = 0;
            for (var y = area.Top; y < area.Bottom; y++)
                for (var x = area.Left; x < area.Right; x++)
                {
                    var i = Index(x, y);
                    var sum = bgr[i] + bgr[i + 1] + bgr[i + 2];
                    if (light ? sum > threshold : sum < threshold) mask[next] = 1;
                    next++;
                }
            return mask;
        }
        static bool Matches(byte[] mask, string expected) =>
            Convert.ToHexString(SHA256.HashData(mask)).Equals(expected, StringComparison.OrdinalIgnoreCase);

        // Full title, Home tab and QQ badge. The badge identifies the channel, never the role.
        var title = Mask(new(45, 120, 140, 75), 180);
        var home = Mask(new(70, 240, 90, 35), 360);
        var channel = Mask(new(1330, 987, 38, 31), 475, light: true);
        var blue = 0;
        for (var x = 70; x < 160; x++)
        {
            var i = Index(x, 269);
            if (bgr[i] > 220 && bgr[i] - bgr[i + 2] > 95) blue++;
        }
        if (blue < 75 || title.Count(b => b == 1) is < 2000 or > 4000 ||
            home.Count(b => b == 1) is < 180 or > 550 || channel.Count(b => b == 1) is < 200 or > 500 ||
            !Matches([.. title, .. home, .. channel], page.SelectionSha256)) return Loc.Get("WG_Selected");

        if (offer != null)
        {
            if (!offer.Valid || CheckWeGameTerms(page, bgr) != WeGameTerms.Absent ||
                WeGamePoint.CentrePanel(bgr)) return Loc.Get("WG_UpdateCheck");
            var glyph = Mask(offer.Label, 180);
            if (glyph.Count(v => v == 1) is < 500 or > 1100 || !Matches(glyph, offer.Mask) ||
                !WeGamePoint.SingleGlyph(bgr, offer.Label)) return Loc.Get("WG_UpdateCheck");
            // The size adds dark strokes. Check the orange rails above and
            // below the whole caption instead of weakening the Start mask.
            int enabled = 0;
            for (var y = 970; y < 1030; y++)
                for (var x = 1430; x < 1750; x++)
                {
                    if (y is >= 983 and < 1023) continue;
                    var i = Index(x, y);
                    if (bgr[i] < 170 && bgr[i + 1] is > 140 and < 230 && bgr[i + 2] > 240) enabled++;
                }
            return enabled >= 320 * 20 * 95 / 100 ? null : Loc.Get("WG_UpdateCheck");
        }

        // Hover animates the icon to the left of the label, not the label itself.
        var label = Mask(WeGameLabel, 180);
        if (label.Count(b => b == 1) is < 500 or > 1000 || !Matches(label, page.StartMaskSha256))
            return Loc.Get("WG_Start");
        var orange = 0;
        for (var y = 970; y < 1030; y++)
            for (var x = 1430; x < 1750; x++)
            {
                var i = Index(x, y);
                if (bgr[i] < 170 && bgr[i + 1] is > 140 and < 230 && bgr[i + 2] > 240) orange++;
            }
        return orange >= 320 * 60 * 85 / 100 ? null : Loc.Get("WG_Start");
    }

    // Only the read-only observer runs here. Cancellation or a late COM reply
    // must never resume a click. The outer launch and queue limits still apply.
    internal static T ObserveWeGamePage<T>(Func<CancellationToken, T> inspect, CancellationToken token,
        int maxMilliseconds = 2000)
    {
        token.ThrowIfCancellationRequested();
        var start = Environment.TickCount64;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        var readToken = limit.Token;
        var read = Task.Factory.StartNew(() => inspect(readToken), readToken,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var observed = read.WaitAsync(TimeSpan.FromMilliseconds(maxMilliseconds), token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (Environment.TickCount64 - start >= maxMilliseconds) throw new TimeoutException();
            return observed;
        }
        finally
        {
            limit.Cancel();
            if (!read.IsCompletedSuccessfully)
                _ = read.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    // No action is entrusted to this observer. Two independently captured pairs
    // precede the pointer move. The third pair must resolve the original target.
    internal sealed class WeGameSequence
    {
        private WeGamePoint.Hit? _original;
        private int _round;
        private bool _invalid;
        private string? _diagnostic;
        internal bool Complete => !_invalid && _round == 3;
        internal bool SameRenderer(nint host, int pid, Point origin, Func<Point, WeGamePoint.Renderer> at)
        {
            var renderer = _original?.Renderer ?? 0;
            if (renderer == 0) return true;
            for (var i = 0; i < 2; i++)
            {
                var p = WeGamePoint.PointAt(i);
                p.Offset(origin);
                var hit = at(p);
                if (!hit.OwnedBy(host, pid) || hit.Child != renderer) return false;
            }
            return true;
        }
        internal bool Hovered => !_invalid && _round >= 2;
        // Both ordinary pairs are followed by a fresh frame before any move onto Start.
        internal bool CardReappeared(WeGameTerms state) => _round is 1 or 2 && state != WeGameTerms.Absent;

        internal bool Read(Func<int, WeGamePoint.Hit?> sample, CancellationToken token)
        {
            if (_invalid || _round >= 3) return false;
            _invalid = true;
            var first = _round == 1 ? 0 : 1;
            foreach (var index in new[] { first, 1 - first })
            {
                token.ThrowIfCancellationRequested();
                var hit = sample(index);
                token.ThrowIfCancellationRequested();
                if (hit == null || (_original ??= hit) != hit) return false;
            }
            _round++;
            _invalid = false;
            return true;
        }

        internal string? CheckControls(Func<bool> visible, Func<int, WeGamePoint.Sample> probe, CancellationToken token)
        {
            var stage = _round switch { 0 => "initial", 1 => "confirm", _ => "hover" };
            var point = "none";
            WeGamePoint.Sample last = default;
            WeGamePoint.Hit? Capture(int index)
            {
                point = index == 1 ? "center" : "edge";
                last = probe(index);
                return last.Hit;
            }
            string Reject(ControlFault reason)
            {
                // Fixed labels only. Never attach nodes, runtime IDs, OCR, or exception text.
                _diagnostic = $"event=WG_Controls stage={stage} point={point} reason={reason}";
                return Loc.Get("WG_Controls");
            }
            try
            {
                if (!visible()) return Reject(ControlFault.LayerBefore);
                if (!Read(Capture, token))
                {
                    if (last.Hit != null)
                        return Reject(last.Hit.DocId != _original?.DocId ? ControlFault.DocumentChanged : ControlFault.TextChanged);
                    return Reject(last.Fault == ControlFault.None ? ControlFault.InvalidRead : last.Fault);
                }
                point = "none";
                return visible() ? null : Reject(ControlFault.LayerAfter);
            }
            catch (ElementNotAvailableException) { return Reject(ControlFault.ElementUnavailable); }
            catch (COMException e) { return Reject(e.HResult == unchecked((int)0x80070005) ? ControlFault.AccessDenied : ControlFault.Com); }
            catch (InvalidOperationException) { return Reject(ControlFault.InvalidRead); }
        }

        // Only the caller can report a completed observation, never a late UIA worker.
        internal void ReportFailure(Action<string>? report, CancellationToken token)
        {
            if (_diagnostic is not { } message) return;
            _diagnostic = null;
            if (token.IsCancellationRequested || report == null) return;
            try { report(message); }
            catch (Exception) { /* A diagnostic must not replace the original refusal. */ }
        }
    }

    private static string? WeGameImageIssue(WeGameVisual page, byte[] pixels)
    {
        if (CheckWeGamePixels(page, pixels) is { } issue) return issue;
        if (!WeGamePoint.SingleGlyph(pixels)) return Loc.Get("WG_Start");
        return WeGamePoint.CentrePanel(pixels) ? Loc.Get("WG_Attention") : null;
    }

    private static string? WeGameOcrIssue(byte[] pixels, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            return LoadWeGameOcr()(pixels, token) ? null : Loc.Get("WG_Attention");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Do not include OCR output, account details or private paths in reports.
            return Loc.Get("WG_Ocr");
        }
    }

    internal static string? CheckWeGameFrame(WeGameVisual page, byte[] pixels, bool hovered, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (WeGameImageIssue(page, pixels) is { } issue) return issue;
        var terms = CheckWeGameTerms(page, pixels);
        if (!hovered || page.CheckedTermsSha256 == null)
            return terms == WeGameTerms.Absent ? WeGameOcrIssue(pixels, token) : Loc.Get("WG_Attention");
        if (terms != WeGameTerms.Verified) return Loc.Get("WG_Attention");

        // Keep both complete image checks intact. Only exclude this exact,
        // independently verified card from OCR, never words or whole rows.
        var copy = pixels.ToArray();
        try
        {
            for (int y = TermsCard.Top; y < TermsCard.Bottom; y++)
                Array.Clear(copy, (y * page.Width + TermsCard.Left) * 3, TermsCard.Width * 3);
            return WeGameOcrIssue(copy, token);
        }
        finally { Array.Clear(copy); }
    }

    internal static bool CanReadWeGameRenderer(WeGameVisual page, WeGameOffer? offer) =>
        offer == null && IsWeGameVisual(page) && IsDigest(page.CheckedTermsSha256);

    private static WeGamePoint.Renderer WeGameRendererAt(Point point)
    {
        var child = WindowFromPoint(point);
        var name = new StringBuilder(80);
        if (child == 0 || GetWindowThreadProcessId(child, out var pid) == 0 ||
            GetClassName(child, name, name.Capacity) <= 0) return default;
        return new(child, GetAncestor(child, 2), (int)pid, name.ToString(),
            IsWindowVisible(child) && IsWindowEnabled(child));
    }

    private static string? ReadWeGamePair(WeGameSequence sequence, WeGameVisual page, Window host, Rectangle rect,
        Func<bool> visible, Func<bool> unchanged, CancellationToken token, WeGameOffer? offer)
    {
        using var dpi = new PhysicalPixels();
        if (!dpi.Ready || !visible()) return Loc.Get("WG_Visible");
        token.ThrowIfCancellationRequested();
        byte[] pixels;
        try { pixels = ReadSurface(rect); }
        catch (Exception e) when (e is ExternalException or ArgumentException) { return Loc.Get("WG_Capture"); }
        try
        {
            token.ThrowIfCancellationRequested();
            if (!visible()) return Loc.Get("WG_Visible");
            if (sequence.Hovered && (offer != null || page.CheckedTermsSha256 != null))
            {
                var expected = offer?.PointAt(0) ?? WeGamePoint.PointAt(0);
                expected.Offset(rect.Location);
                if (!GetCursorPos(out var actual) || actual != expected) return Loc.Get("WG_Changed");
            }
            var issue = offer == null ? CheckWeGameFrame(page, pixels, sequence.Hovered, token)
                : CheckUpdateFrame(page, pixels, offer, token);
            if (issue != null) return issue;
        }
        finally { Array.Clear(pixels); }

        var changed = ControlFault.None;
        bool Same()
        {
            if (token.IsCancellationRequested || !unchanged()) changed = ControlFault.SurfaceChanged;
            else if (GetWindowThreadProcessId(host.Handle, out var pid) == 0 || pid != host.Pid)
                changed = ControlFault.WindowProcess;
            else return true;
            return false;
        }
        WeGamePoint.Sample Read(int index)
        {
            var p = offer?.PointAt(index) ?? WeGamePoint.PointAt(index);
            p.Offset(rect.Location);
            if (!Same()) return new(changed);
            var child = WindowFromPoint(p);
            if (GetAncestor(child, 2) != host.Handle) return new(ControlFault.PointRoot);
            // CheckWeGameFrame has just matched the title, selected tab, QQ, exact start
            // glyph and OCR. The alternate path also needs the pinned hover card.
            var allowRenderer = CanReadWeGameRenderer(page, offer);
            var nodes = WeGamePoint.ReadNodes(p, host.Pid, Same, token, out var foreign, offer, allowRenderer);
            token.ThrowIfCancellationRequested();
            if (!Same() || changed != ControlFault.None) return new(changed);
            if (foreign) return new(ControlFault.NodeProcess);
            if (allowRenderer && nodes.Count != 0 && nodes[0].Kind == ControlType.Pane.Id)
            {
                var renderer = WeGameRendererAt(p);
                token.ThrowIfCancellationRequested();
                if (!Same()) return new(changed);
                if (renderer.Child != child) return new(ControlFault.PointRoot);
                return WeGamePoint.InspectRenderer(host.Pid, rect, host.Handle, renderer, nodes);
            }
            return WeGamePoint.Inspect(host.Pid, rect, nodes, offer);
        }
        return sequence.CheckControls(visible, Read, token);
    }

    // The shortcut can start the game before a Start click. Keep the verified
    // platform identity for this attempt if its CEF window disappears. This
    // evidence permits only attachment, never ownership or a close request.
    internal sealed class WeGameShortcut(long observed)
    {
        internal Action<string>? Report { get; init; }
        private Window? _owner;
        private Window? _previousBackground;
        internal WeGameUpdateFlow Update { get; } = new();
        internal Func<Window, bool>? ReentryValid { get; init; }

        // Only used after the verified Start action. A background observation
        // must never count towards the two ready samples or confer ownership.
        internal Observation Describe(Observation observation)
        {
            var background = observation.WeGameBackground;
            bool repeated = background != null && background == _previousBackground;
            _previousBackground = background;
            return repeated ? observation with { Reason = Loc.Get("WG_Background") } : observation;
        }

        internal bool AttachOnly { get; private set; }
        internal void ClientAppeared() => AttachOnly = true;

        internal StartupOrigin? Observe(Window? current)
        {
            if (_owner != null && current != null && current != _owner) return null;
            _owner ??= current;
            return _owner == null ? null : new(_owner, Math.Max(observed, _owner.Created));
        }
    }

    private static Observation InspectWeGameVisual(OfficialLauncherProfile profile, WeGameVisual page,
        WeGameShortcut shortcut, CancellationToken token, long? deadline)
    {
        CheckLaunchDeadline(token, deadline, Environment.TickCount64);
        var client = FindBoundClient(profile, out var running);
        if (running) shortcut.ClientAppeared();
        var browser = FindWindow(profile.UiLauncherPath!, null, out _);
        var owner = browser == null ? null : WeGameOwner(profile, browser);
        if ((browser != null && owner == null) || shortcut.Observe(owner) is not { } verified)
            return new(Step.Wait, Reason: Loc.Get("WG_Window"));
        // A shortcut or another actor can open the game before a button is pressed.
        // Never issue a second start or claim ownership of an external launch.
        if (shortcut.AttachOnly)
        {
            if (client == null || !MatchesLauncherDigest(verified.Host.Image, page.RootSha256))
                return new(Step.Wait, Reason: Loc.Get("WG_Client"));
            return ObserveWeGameClient(verified, client,
                pid => ProcessAncestry.SnapshotParentIds().GetValueOrDefault(pid), HasLaunchOrigin);
        }
        if (browser == null || owner == null || !shortcut.Update.SameWindow(browser))
            return shortcut.Update.Wait();
        WeGameOffer? offer = null;
        var initial = true; var busy = false;
        var sequence = new WeGameSequence();
        var surface = Rectangle.Empty;
        // OwnerValid runs again immediately before mouse-down. Reject a same-root
        // overlay or renderer swap at either calibrated point, even after hover.
        bool SameRenderer() => sequence.SameRenderer(browser.Handle, browser.Pid, surface.Location, WeGameRendererAt);
        string? CheckText(Rectangle area, Func<bool> visible, Func<bool> unchanged)
        {
            surface = area;
            try
            {
                var issue = ObserveWeGamePage(ct => ReadWeGamePair(sequence, page, browser, area, visible, unchanged, ct, offer), token);
                if (issue != null) sequence.ReportFailure(shortcut.Report, token);
                return issue;
            }
            catch (TimeoutException) { token.ThrowIfCancellationRequested(); return Loc.Get("WG_Stale"); }
        }
        string? CheckPixels(byte[] pixels)
        {
            if (!sequence.Complete)
            {
                if (offer != null) return CheckWeGamePixels(page, pixels, offer);
                if (WeGameImageIssue(page, pixels) is { } issue)
                {
                    if (initial && shortcut.ReentryValid == null && profile.UpdateButton == "更新")
                    {
                        try
                        {
                            var detected = ObserveWeGamePage(ct =>
                            {
                                var copy = pixels.ToArray();
                                try { return ReadWeGameOffer(copy, ct); }
                                finally { Array.Clear(copy); }
                            }, token, 750);
                            busy = detected.Busy;
                            if (busy) return Loc.Get("WG_Updating");
                            if (!shortcut.Update.Pending && detected.Offer != null &&
                                CheckWeGamePixels(page, pixels, detected.Offer) == null)
                            {
                                offer = detected.Offer;
                                return null; // Discard the Start target. Re-read at the measured update label.
                            }
                        }
                        catch (TimeoutException) { token.ThrowIfCancellationRequested(); return Loc.Get("WG_Stale"); }
                    }
                    return issue;
                }
                return page.CheckedTermsSha256 != null && sequence.CardReappeared(CheckWeGameTerms(page, pixels))
                    ? Loc.Get("WG_Attention") : null;
            }
            // A login overlay may appear while the hit test is running. Read the
            // final frame again without sharing a buffer with a delayed OCR call.
            try
            {
                return ObserveWeGamePage(ct =>
                {
                    var copy = pixels.ToArray();
                    try { return offer == null ? CheckWeGameFrame(page, copy, true, ct) : CheckUpdateFrame(page, copy, offer, ct); }
                    finally { Array.Clear(copy); }
                }, token, 750);
            }
            catch (TimeoutException) { token.ThrowIfCancellationRequested(); return Loc.Get("WG_Stale"); }
        }
        var visual = new VisualPage("WG", "CefTopWindow", page.RootSha256, page.Width,
            page.Height, page.Dpi, WeGameAction, owner, CheckPixels,
            () => WeGameOwner(profile, browser) == owner && SameRenderer() && (shortcut.ReentryValid?.Invoke(browser) ?? true),
            CheckText, deadline);
        var result = InspectVisualPage(profile, browser, visual, token);
        initial = false;
        if (result.Step == Step.Start && offer != null)
            result = InspectVisualPage(profile, browser, visual with { Target = offer.Target }, token);
        return shortcut.Update.Observe(browser, result, offer != null, busy, token);
    }


    private static Observation WaitForWeGameClient(OfficialLauncherProfile profile, StartupOrigin? origin)
    {
        Window? background = null;
        var raw = FindWindow(profile.ClientPath, profile.ClientTitle, out _);
        var client = MatchWeGameClient(raw, profile.ClientTitle, profile.HandoffForeground, w => background = w);
        return CheckWeGameClient(origin, client, background,
            pid => ProcessAncestry.SnapshotParentIds().GetValueOrDefault(pid), HasLaunchOrigin);
    }

    private static Window? FindBoundClient(OfficialLauncherProfile profile, out bool running)
    {
        // An invalid window does not mean the process has exited. Never relaunch it.
        var client = FindWindow(profile.ClientPath, profile.ClientTitle, out running);
        return profile.WeGameVisual == null ? client :
            ResolveWeGameClient(client, profile.ClientTitle, profile.HandoffForeground);
    }

    // MainWindowHandle can select an input indicator in the same process.
    // Accept a replacement only for this exact indicator and only in the
    // foreground. A hidden client, dialog or other game cannot replace it.
    internal static Window? SelectWeGameClient(Window primary, string? title, nint foreground,
        Func<nint, string> className, Func<Window, bool> usable)
    {
        var name = className(primary.Handle);
        if (name == "UAC_InputIndicatorOverlayWnd" && string.IsNullOrWhiteSpace(title) &&
            foreground != 0 && foreground != primary.Handle)
        {
            primary = primary with { Handle = foreground };
            name = className(foreground);
        }
        return name == "UnityWndClass" && usable(primary) ? primary : null;
    }

    private static Window? ResolveWeGameClient(Window? client, string? title = null, bool allowHandoff = false) =>
        MatchWeGameClient(client, title, allowHandoff, null);

    private static Window? MatchWeGameClient(Window? client, string? title, bool allowHandoff, Action<Window>? background)
    {
        if (client == null) return null;
        using var dpi = new PhysicalPixels();
        if (!dpi.Ready) return null;
        var foreground = GetForegroundWindow();
        string ClassOf(nint handle)
        {
            if (GetWindowThreadProcessId(handle, out var pid) == 0 || pid != client.Pid) return "";
            var name = new StringBuilder(128);
            return GetClassName(handle, name, name.Capacity) > 0 ? name.ToString() : "";
        }
        bool Ready(Window owner)
        {
            var h = owner.Handle;
            bool Stable() => IsWindowVisible(h) && IsWindowEnabled(h) && !IsIconic(h) &&
                !IsHungAppWindow(h) && GetLastActivePopup(h) == h && GetAncestor(h, 3) == h &&
                (h == client.Handle || GetLastActivePopup(client.Handle) == client.Handle);
            var p = Point.Empty;
            if (!Stable() || !GetClientRect(h, out var size) || size.Width < 400 || size.Height < 250 ||
                !ClientToScreen(h, ref p)) return false;
            if (foreground != h)
            {
                if (allowHandoff) return h == client.Handle && IsOriginalOwner(owner);
                if (background == null || h != client.Handle || foreground == 0) return false;
            }
            bool Owned(int x, int y) => GetAncestor(WindowFromPoint(new(x, y)), 2) == h;
            if (!Owned(p.X + size.Width / 2, p.Y + size.Height / 2) || !OwnsClientGrid(new Rectangle(p, size.Size), Owned) ||
                !IsOriginalOwner(owner) || !Stable() || GetForegroundWindow() != foreground) return false;
            if (foreground == h) return true;
            background?.Invoke(owner);
            return false;
        }
        return SelectWeGameClient(client, title, foreground, ClassOf, Ready);
    }

    internal static Observation ObserveWeGameClient(StartupOrigin? origin, Window? client, Func<int, int> parentId,
        Func<StartupOrigin, Window, bool> sameOwner) =>
        CheckWeGameClient(origin, client, null, parentId, sameOwner);

    internal static Observation CheckWeGameClient(StartupOrigin? origin, Window? client, Window? background,
        Func<int, int> parentId, Func<StartupOrigin, Window, bool> sameOwner)
    {
        var candidate = client ?? background;
        if (candidate == null || origin == null || candidate.Created <= origin.Requested ||
            parentId(candidate.Pid) != origin.Host.Pid || !sameOwner(origin, candidate))
            return new(Step.Wait, Reason: Loc.Get("WG_Client"));
        return client != null
            ? new(Step.Ready, Client: client, Reason: Loc.Get("WG_Client"))
            : new(Step.Wait, Reason: Loc.Get("WG_Client")) { WeGameBackground = background };
    }
}
