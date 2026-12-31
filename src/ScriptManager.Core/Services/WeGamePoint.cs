using System.Drawing;
using System.Windows.Automation;

namespace ScriptManager.Core.Services;

// The measured CEF page exposes mirrored documents. Hit testing follows
// the frontmost text at both physical locations, never a descendant scan.
internal static class WeGamePoint
{
    internal const int Width = 1920, Height = 1080;
    internal static readonly Rectangle Label = new(1585, 987, 61, 31);
    internal static Point PointAt(int index) => index == 0 ? new(1588, 1000) : new(1615, 1002);
    internal sealed record Node(int Pid, int Kind, Rectangle Area, bool Enabled, bool Hidden,
        bool Password, bool Action, bool Focusable, bool Dialog, string Id, bool Start)
    {
        internal bool Update { get; init; }
        internal int NativeHandle { get; init; }
    }
    internal sealed record Hit(string TextId, string DocId)
    {
        internal Rectangle UpdateArea { get; init; }
        internal nint Renderer { get; init; }
    }
    internal enum Fault
    {
        None, LayerBefore, LayerAfter, SurfaceChanged, WindowProcess, PointRoot, NodeProcess,
        Empty, PassiveSurface, Unsafe, Geometry, Structure, PathId, DocumentChanged, TextChanged,
        ElementUnavailable, AccessDenied, Com, InvalidRead
    }
    internal readonly record struct Sample(Fault Fault, Hit? Hit = null);

    static bool Safe(Node n, int pid) => n.Pid == pid && n.Enabled && !n.Hidden && !n.Password && !n.Dialog;
    internal static Hit? Path(int pid, Rectangle client, IReadOnlyList<Node> path) => Inspect(pid, client, path).Hit;

    internal static Sample Inspect(int pid, Rectangle client, IReadOnlyList<Node> path,
        OfficialLauncher.WeGameOffer? offer = null)
    {
        if (pid <= 0 || client.Size != new Size(Width, Height)) return new(Fault.Geometry);
        if (path.Count == 0) return new(Fault.Empty);
        // A full-page Custom element can appear while CEF is loading. It is never a start button.
        if (path is [{ Start: false, Action: false, Focusable: false } surface] &&
            surface.Kind == ControlType.Custom.Id && surface.Area == client && Safe(surface, pid) &&
            !string.IsNullOrWhiteSpace(surface.Id)) return new(Fault.PassiveSurface);
        if (path.Any(n => !Safe(n, pid))) return new(Fault.Unsafe);
        if (path.Count != 11) return new(Fault.Structure);
        var start = path[0]; var doc = path[^1];
        var label = offer?.Label ?? Label; label.Offset(client.Location);
        if (start.Kind != ControlType.Text.Id || (offer == null ? !start.Start : !start.Update) ||
            start.Start == start.Update || start.Action || start.Focusable ||
            doc.Kind != ControlType.Document.Id) return new(Fault.Structure);
        if (doc.Area != client) return new(Fault.Geometry);
        if (offer == null ? start.Area != label :
            Math.Abs(start.Area.Left - label.Left) > 4 || start.Area.Y != label.Y ||
            start.Area.Height != label.Height || start.Area.Width is < 56 or > 250 ||
            start.Area.Right > client.Left + 1750) return new(Fault.Geometry);
        if (string.IsNullOrWhiteSpace(doc.Id)) return new(Fault.PathId);
        var name = doc.Id;
        if (start.Id.StartsWith(name + ".4.", StringComparison.Ordinal)) name += ".4";
        foreach (var (bit, index) in new[] { 0, 0, 0, 1, 1, 0, 1, 0, 0, 1 }.Select((n, i) => (n, i)))
        {
            name += "." + bit;
            var node = path[9 - index];
            if (node.Id != name) return new(Fault.PathId);
            if (index != 9 && node.Kind != ControlType.Custom.Id) return new(Fault.Structure);
        }
        return new(Fault.None, new(start.Id, doc.Id) { UpdateArea = offer == null ? default : start.Area });
    }

    // Some verified QQ pages expose only the native CEF hierarchy. This is not a
    // fallback for a changed text path. Require both ends of the native window chain.
    internal readonly record struct Renderer(nint Child, nint Root, int Pid, string ClassName, bool Available)
    {
        internal bool OwnedBy(nint host, int pid) => host != 0 && pid > 0 && Child != 0 && Child != host &&
            Root == host && Pid == pid && ClassName == "Chrome_RenderWidgetHostHWND" && Available;
    }

    internal static Sample InspectRenderer(int pid, Rectangle client, nint host, Renderer renderer,
        IReadOnlyList<Node> path)
    {
        if (!renderer.OwnedBy(host, pid)) return new(Fault.PointRoot);
        if (path.Count != 4 || path[3].Kind != ControlType.Window.Id ||
            path.Take(3).Any(n => n.Kind != ControlType.Pane.Id)) return new(Fault.Structure);
        if (client.Size != new Size(Width, Height) || path.Any(n => n.Area != client)) return new(Fault.Geometry);
        if (path.Any(n => !Safe(n, pid) || n.Action || n.Start || n.Update)) return new(Fault.Unsafe);
        if (path[0].NativeHandle != unchecked((int)renderer.Child) ||
            path[3].NativeHandle != unchecked((int)host)) return new(Fault.PointRoot);
        if (path.Any(n => string.IsNullOrWhiteSpace(n.Id)) ||
            path.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != 4) return new(Fault.PathId);
        return new(Fault.None, new(path[0].Id, string.Join('|', path.Select(n => n.Id))) { Renderer = renderer.Child });
    }

    // Acquire a single element at a known point, then its ancestors. No sibling,
    // root descendant, subtree or document-content enumeration.
    internal static List<Node> Probe(Point screen, int pid, Func<bool> still, CancellationToken ct) =>
        ReadNodes(screen, pid, still, ct, out _);

    internal static List<Node> ReadNodes(Point screen, int pid, Func<bool> still, CancellationToken ct, out bool foreign,
        OfficialLauncher.WeGameOffer? offer = null, bool allowRenderer = false)
    {
        foreign = false;
        var renderer = false;
        var rows = new List<Node>();
        var req = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            TreeFilter = Automation.RawViewCondition,
            AutomationElementMode = AutomationElementMode.Full
        };
        if (allowRenderer && offer == null) req.Add(AutomationElement.NativeWindowHandleProperty);
        foreach (var p in new[] {AutomationElement.ProcessIdProperty,AutomationElement.ControlTypeProperty,
            AutomationElement.RuntimeIdProperty,AutomationElement.IsOffscreenProperty,AutomationElement.IsEnabledProperty,
            AutomationElement.BoundingRectangleProperty,AutomationElement.IsPasswordProperty,
            AutomationElement.IsInvokePatternAvailableProperty,AutomationElement.IsKeyboardFocusableProperty,
            AutomationElement.LocalizedControlTypeProperty}) req.Add(p);
        ct.ThrowIfCancellationRequested();
        if (!still()) return rows;
        AutomationElement? n;
        using (req.Activate()) n = AutomationElement.FromPoint(new System.Windows.Point(screen.X, screen.Y));
        for (int depth = 0; depth <= 10 && n != null; depth++)
        {
            ct.ThrowIfCancellationRequested();
            var c = n.Cached;
            if (c.ProcessId != pid) { foreign = true; break; }
            if (!still()) break;
            var id = n.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) is int[] { Length: > 0 } rid ?
                string.Join('.', rid) : "";
            var r = c.BoundingRectangle;
            var area = !r.IsEmpty ? new Rectangle((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height) : Rectangle.Empty;
            var dialog = c.LocalizedControlType?.Trim() ?? "";
            var caption = depth == 0 && !c.IsPassword && c.ControlType == ControlType.Text ? n.Current.Name?.Trim() : null;
            if (depth == 0) renderer = allowRenderer && offer == null && c.ControlType == ControlType.Pane;
            var update = offer?.Matches(caption) == true;
            var goodText = offer == null ? caption == "启动" : update;
            rows.Add(new(c.ProcessId, c.ControlType.Id, area, c.IsEnabled, c.IsOffscreen, c.IsPassword,
                n.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) is not false,
                c.IsKeyboardFocusable, dialog is "对话框" or "對話方塊" || dialog.Equals("dialog", StringComparison.OrdinalIgnoreCase),
                id, caption == "启动") { Update = update, NativeHandle = renderer ? c.NativeWindowHandle : 0 });
            if (!Safe(rows[^1], pid) || (renderer
                ? depth == 3 || c.ControlType != ControlType.Pane
                : c.ControlType == ControlType.Document || depth == 10 || !goodText && depth == 0)) break;
            ct.ThrowIfCancellationRequested();
            n = TreeWalker.RawViewWalker.GetParent(n, req);
        }
        return rows;
    }

    // The calibrated QQ panel has exactly one black two-character glyph mask. Confirm
    // the complete mask at every matching midline, including laterally shifted duplicates.
    internal static bool SingleGlyph(byte[] bgr, Rectangle? update = null)
    {
        var label = update ?? Label;
        if (bgr.Length != Width * Height * 3) return false;
        var bin = new byte[Width * Height];
        try
        {
            for (int i = 0, j = 0; i < bin.Length; i++, j += 3)
                bin[i] = (byte)(bgr[j] + bgr[j + 1] + bgr[j + 2] < 180 ? 1 : 0);
            var row = label.Height / 2;
            var sample = bin.AsSpan((label.Top + row) * Width + label.Left, label.Width);
            if (!sample.Contains((byte)1) || !sample.Contains((byte)0)) return false;
            for (int y = row; y <= Height - label.Height + row; y++)
            {
                var line = bin.AsSpan(y * Width, Width);
                for (int from = 0; from <= Width - label.Width;)
                {
                    var rel = line[from..].IndexOf(sample);
                    if (rel < 0) break;
                    var x = from + rel; from = x + 1;
                    if (x == label.Left && y == label.Top + row) continue;
                    var same = true;
                    for (int h = 0; h < label.Height; h++)
                        if (!bin.AsSpan((y - row + h) * Width + x, label.Width).SequenceEqual(
                            bin.AsSpan((label.Y + h) * Width + label.X, label.Width))) { same = false; break; }
                    if (same) return false;
                }
            }
            return true;
        }
        finally { Array.Clear(bin); }
    }

    // Independent veto for a central rectangular panel, even if all four anchors
    // remain visible behind it and the panel text is too small or too large for OCR.
    internal static bool CentrePanel(byte[] pixels)
    {
        if (pixels.Length != Width * Height * 3) return true;
        bool Edge(bool vertical, int at, int from, int to)
        {
            var good = 0; var examined = 0;
            for (var p = from; p < to; p += 4)
            {
                int index = 3 * (vertical ? p * Width + at : at * Width + p);
                int delta = 3 * (vertical ? 1 : Width);
                var left = index - 2 * delta; var right = index + delta;
                var contrast = Math.Abs(pixels[left] - pixels[right]) + Math.Abs(pixels[left + 1] - pixels[right + 1]) +
                    Math.Abs(pixels[left + 2] - pixels[right + 2]);
                if (contrast >= 45) good++;
                examined++;
            }
            return examined > 0 && good * 4 >= examined * 3;
        }
        var xEdges = new List<int>();
        var yEdges = new List<int>();
        for (int x = 295; x < 1695; x++)
            if (Math.Abs(x - 960) >= 110 && Edge(true, x, 505, 575) && (xEdges.Count == 0 || x - xEdges[^1] > 4)) xEdges.Add(x);
        if (xEdges.Count < 2) return false;
        for (int y = 118; y < 950; y++)
            if (Math.Abs(y - 540) >= 42 && Edge(false, y, 896, 1024) && (yEdges.Count == 0 || y - yEdges[^1] > 4)) yEdges.Add(y);
        if (yEdges.Count < 2) return false;
        if (xEdges.Count > 18 || yEdges.Count > 18) return true;
        foreach (var x0 in xEdges.Where(x => x < 960))
            foreach (var x1 in xEdges.Where(x => x > 960))
                foreach (var y0 in yEdges.Where(y => y < 540))
                    foreach (var y1 in yEdges.Where(y => y > 540))
                        if (Edge(true, x0, y0 + 16, y1 - 16) && Edge(true, x1, y0 + 16, y1 - 16) &&
                           Edge(false, y0, x0 + 16, x1 - 16) && Edge(false, y1, x0 + 16, x1 - 16)) return true;
        return false;
    }

}
