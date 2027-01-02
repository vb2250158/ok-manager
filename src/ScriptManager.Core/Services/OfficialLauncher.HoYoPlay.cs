using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using ScriptManager.Core.Models;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // A single poller publishes immutable snapshots. A stuck UIA call may return after
    // cancellation: the owner keeps its earlier Attempted snapshot and never waits on UIA.
    internal sealed class HoyoProgress
    {
        private volatile HoyoLaunchReceipt? _receipt;
        internal HoyoLaunchReceipt? Receipt => _receipt;
        internal long? Deadline { get; set; }
        internal Func<bool>? BoundClientRunning { get; set; }

        // A UIA call can still be in the provider when the queue times out.
        internal string TimeoutReason(string fallback) => Receipt switch
        {
            { Start: HoyoAction.Attempted } => Loc.Get("HY_StartPending"),
            { Update: HoyoAction.Attempted } => Loc.Get("HY_UpdatePending"),
            { Launcher: HoyoAction.Attempted } or { Selection: HoyoAction.Attempted } => Loc.Get("HY_PagePending"),
            { Client: HoyoClient.ProcessSeen } => Loc.Get("HY_ProcessOnly"),
            { Client: HoyoClient.WindowSeen } => Loc.Get("HY_WindowOnly"),
            _ => fallback
        };

        internal void Begin() => _receipt = new(HoyoAction.NotAttempted, HoyoAction.NotAttempted,
            HoyoAction.NotAttempted, HoyoAction.NotAttempted, HoyoClient.NotSeen);
        internal bool Seen => _receipt is { Client: not HoyoClient.NotSeen };

        internal void Observe(Observation observation)
        {
            if (observation.Client != null) _receipt = _receipt! with { Client = HoyoClient.WindowSeen };
            else if (observation.ClientRunning && !Seen) _receipt = _receipt! with { Client = HoyoClient.ProcessSeen };
        }

        internal void Confirm(bool fresh) => _receipt = _receipt! with
        {
            Client = fresh ? HoyoClient.NewWindowConfirmed : HoyoClient.Confirmed
        };

        internal void Mark(Step step, HoyoAction action)
        {
            var row = _receipt!;
            _receipt = step switch
            {
                Step.Launch => row with { Launcher = action },
                Step.Select => row with { Selection = action },
                Step.Update => row with { Update = action },
                Step.Start => row with { Start = action },
                _ => row
            };
        }
    }

    // The root shortcut and the selected UIA tab are alternatives for the same
    // request. A foreground activation is not a game selection.
    internal static Observation HoyoPageCommand(Observation action, bool noControls) =>
        action with
        {
            RequestsHoyoPage = true,
            Reason = Loc.Get(noControls ? "HY_NoControls" : "HY_Page")
        };

    internal static Observation? HoyoShellState(bool calibrated, int count, bool passive)
    {
        // Missing descendants are diagnostic only. A visual probe still
        // requires a measured, passive shell and a valid calibration.
        if (count == 0)
            return new(calibrated ? Step.Wait : Step.Select, Reason: Loc.Get("HY_NoControls")) { NoHoyoControls = true };
        if (!passive || count is < 1 or > 7) return null;
        return calibrated ? new(Step.Wait, Reason: Loc.Get("HY_Selected")) { BlankHoyoShell = true }
            : new(Step.Select, Reason: Loc.Get("HY_NoControls")) { NoHoyoControls = true };
    }

    internal static bool OwnsHoyoClient(string id, StartupOrigin? origin, Window client,
        Func<StartupOrigin, Window, bool> matches) =>
        IsNewClient(id, origin, client) && matches(origin!, client);

    // Keep only the source type and UIA runtime IDs for two polls. Never retain
    // a URL or a UIA node. A native selected tab may have no ancestor Document.
    internal sealed record HoyoPageCheck(string Source, Func<Observation?> Read,
        Func<Observation?>? ReadKnown = null, Func<bool>? SameWindow = null);

    private static bool HoyoWindowReady(Window host)
    {
        var hwnd = host.Handle;
        if (!IsOriginalOwner(host) || !IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd) || IsIconic(hwnd)) return false;
        var popup = GetLastActivePopup(hwnd);
        return popup == hwnd || (popup != 0 && !IsWindowVisible(popup));
    }

    // A web dialog can appear after the last enumeration without disabling its parent.
    private static bool HoyoHasDialog(AutomationElement root) =>
        root.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(LauncherDialogButtons.Select(label =>
                new PropertyCondition(AutomationElement.NameProperty, label)).ToArray()))) != null;

    private static string HoyoSource(AutomationElement node, string kind) =>
        kind + ":" + string.Join('.', node.GetRuntimeId());

    // A Chromium child window may expose its class name as a document title.
    // This is never page identity. Only a verified pair of routed game documents can use it.
    internal const string LegacyHoyoTitle = "Chrome Legacy Window";
    internal sealed record HoyoDocument(string Id, int Pid, int Handle);

    internal static bool IsRailDocument(string game, string name, string? value, int handle)
    {
        const string origin = "https://hyp-api.mihoyo.com/hypfe/index.html";
        const string route = "#/hkrpg_cn";
        if (game != "崩坏：星穹铁道" || name != (handle == 0 ? "" : LegacyHoyoTitle) ||
            value == null || !value.StartsWith(origin, StringComparison.Ordinal) ||
            !value.EndsWith(route, StringComparison.Ordinal) || !IsGamePage(game, value)) return false;

        // Only a literal key and game selector can identify the page. Allow encoded
        // labels like a language name, never a second selector or nested destination.
        var query = value[origin.Length..^route.Length];
        if (query.Length == 0) return true;
        if (query[0] != '?') return false;
        var selected = false;
        foreach (var field in query[1..].Split('&'))
        {
            var eq = field.IndexOf('=');
            if (eq <= 0 || field[..eq].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))) return false;
            var key = field[..eq].Replace("_", "").Replace("-", "").ToLowerInvariant();
            if (key is "game" or "gamebiz" or "gameid" or "product")
            {
                if (selected || field[(eq + 1)..] != "hkrpg_cn") return false;
                selected = true;
            }
            if (key is "route" or "redirect" or "redirecturi" or "redirecturl" or "url" or "returnurl" or
                "callback" or "next" or "target") return false;
            if (Uri.UnescapeDataString(field[(eq + 1)..]).Any(c =>
                !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.' or '~'))) return false;
        }
        return true;
    }

    internal static bool MatchesRailDocuments(HoyoPair pair, HoyoDocument native, HoyoDocument? mirror) =>
        pair.Mirror is { } other && mirror is { Handle: 0 } && native.Handle != 0 &&
        native.Pid == pair.Host.Pid && mirror.Pid == pair.Host.Pid &&
        pair.First.Document == native.Id && other.First.Document == mirror.Id;

    private static bool HoyoAncestors(AutomationElement button, AutomationElement root, string game,
        List<string> sources, HoyoDocument? expected = null)
    {
        var matched = false;
        try
        {
            var walker = TreeWalker.RawViewWalker;
            for (var at = walker.GetParent(button); at != null; at = walker.GetParent(at))
            {
                var parent = at.Current;
                if (parent.ControlType == ControlType.Document)
                {
                    var name = parent.Name;
                    var value = at.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
                        ? ((ValuePattern)pattern).Current.Value : null;
                    if (parent.IsOffscreen || !parent.IsEnabled) return false;
                    if (expected != null)
                    {
                        if (matched || Automation.Compare(at, root) ||
                            expected.Pid != parent.ProcessId || expected.Handle != parent.NativeWindowHandle ||
                            expected.Id != string.Join('.', at.GetRuntimeId()) ||
                            !IsRailDocument(game, name, value, expected.Handle)) return false;
                        matched = true;
                        sources.Add(HoyoSource(at, "Rail:" + expected.Handle));
                    }
                    else
                    {
                        if (ForeignHoyoDocument(game, name.Trim()) || ForeignHoyoDocument(game, value)) return false;
                        sources.Add(HoyoSource(at, IsGamePage(game, value) ? "AncestorRoute" : "Ancestor"));
                    }
                }
                if (Automation.Compare(at, root)) return expected == null || matched;
            }
            return false;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { return false; }
    }

    private static Observation OnHoyoPage(OfficialLauncherProfile profile, Window host, List<string> sources,
        Observation action, List<AutomationElement>? known, List<SelectionItemPattern>? selected,
        bool recheckDocuments = false)
    {
        if (selected?.Any(tab => !tab.Current.IsSelected) == true)
            return new(Step.Wait, Reason: Loc.Get("HY_Page"));

        Observation? Refresh(bool onlyKnown)
        {
            if (!HoyoWindowReady(host)) return null;
            try
            {
                // A title exception needs a fresh inventory, including newly inserted
                // dialogs and documents. Ordinary pages only re-read known controls.
                var last = onlyKnown && !recheckDocuments
                    ? InspectControls(profile, host, only: known)
                    : InspectControls(profile, host, remember: []);
                return HoyoWindowReady(host) ? last : null;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { return null; }
        }
        sources.Sort(StringComparer.Ordinal);
        return action with { HoyoPage = new(string.Join(';', sources), () => Refresh(false),
            known == null ? null : () => Refresh(true), () => HoyoWindowReady(host)) };
    }

    private static bool SameHoyoAction(Observation original, Observation? fresh) =>
        fresh?.Invoke != null && original.Step == fresh.Step && original.LauncherOwner == fresh.LauncherOwner &&
        original.Pair == fresh.Pair && original.Control == fresh.Control && original.HoyoPage != null &&
        original.HoyoPage.Source == fresh.HoyoPage?.Source;

    // The one-button case also needs two matching observations. Never store a UIA object
    // or document content across polls. Refresh the callback immediately before dispatch.
    internal sealed record HoyoControl(Window Host, Step Step, string? Runtime, Rect Bounds);

    internal static bool ForeignHoyoDocument(string selected, string? text) =>
        !string.IsNullOrWhiteSpace(text) && text is not ("米哈游启动器" or "HYP") &&
        text.Replace(':', '：') != selected && !IsGamePage(selected, text);

    // Some HYP pages expose two distinct sibling buttons over the very same action.
    // Compare identities and geometry, never retain the Document query or its URL.
    internal sealed record HoyoButton(int Pid, string Runtime, string Group, string Document, string Page, Rect Bounds,
        Rect DocumentBounds = default, string? Pane = null);
    internal sealed record HoyoPair(Window Host, HoyoButton First, string Second, HoyoPair? Mirror = null);

    private static bool IsHoyoPage(OfficialLauncherProfile profile, Window host) =>
        profile.MatchHoyoButtonPair && profile.StartButton == "开始游戏" &&
        profile.SelectedGame is "绝区零" or "崩坏：星穹铁道" &&
        profile.UiLauncherPath is { } path && Path.GetFileName(path).Equals("HYP.exe", StringComparison.OrdinalIgnoreCase) &&
        host.Image.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

    private static HoyoButton? ReadHoyoButton(AutomationElement button) => ReadHoyoButton(button, null);

    private static HoyoButton? ReadHoyoButton(AutomationElement button, HoyoDocument? expected)
    {
        var b = button.Current;
        if (b.ControlType != ControlType.Button || b.IsOffscreen || !b.IsEnabled || b.Name.Trim() != "开始游戏")
            return null;
        var walker = TreeWalker.RawViewWalker;
        var group = walker.GetParent(button);
        if (group == null) return null;
        var g = group.Current;
        if ((g.ControlType != ControlType.Group && g.ControlType != ControlType.Custom) || g.IsOffscreen || !g.IsEnabled ||
            g.ProcessId != b.ProcessId || g.BoundingRectangle != b.BoundingRectangle)
            return null;

        for (var node = walker.GetParent(group); node != null; node = walker.GetParent(node))
        {
            var doc = node.Current;
            if (doc.ProcessId != b.ProcessId) break;
            if (doc.ControlType != ControlType.Document) continue;
            if (doc.IsOffscreen || !doc.IsEnabled || !node.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
                return null;
            var url = ((ValuePattern)pattern).Current.Value;
            var page = IsGamePage("绝区零", url) ? "绝区零" : IsGamePage("崩坏：星穹铁道", url) ? "崩坏：星穹铁道" : null;
            if (page == null) return null;
            var id = string.Join('.', node.GetRuntimeId());
            if (expected != null && (expected.Id != id || expected.Handle != doc.NativeWindowHandle ||
                !IsRailDocument(page, doc.Name, url, expected.Handle))) return null;
            return new(b.ProcessId, string.Join('.', button.GetRuntimeId()), string.Join('.', group.GetRuntimeId()),
                id, page, b.BoundingRectangle, doc.BoundingRectangle,
                BrowserPane(node, b.ProcessId));
        }
        return null;
    }

    // The native document and its accessibility mirror share a real pane above the proxy controls.
    private static string? BrowserPane(AutomationElement document, int pid)
    {
        var walker = TreeWalker.RawViewWalker;
        for (var node = walker.GetParent(document); node != null; node = walker.GetParent(node))
        {
            var control = node.Current;
            if (control.ProcessId != pid) break;
            if (control.ControlType == ControlType.Pane && node.GetRuntimeId() is { Length: 2 } identity)
                return string.Join('.', identity);
        }
        return null;
    }

    internal static HoyoPair? MatchHoyoButtons(OfficialLauncherProfile profile, Window host,
        IReadOnlyList<HoyoButton?> buttons)
    {
        if (buttons.Count is not (2 or 4)) return null;
        var primary = MatchHoyoPair(profile, host, buttons[0], buttons[1]);
        if (primary == null || buttons.Count == 2) return primary;

        var mirror = MatchHoyoPair(profile, host, buttons[2], buttons[3]);
        if (mirror == null) return null;
        var a = primary.First;
        var b = mirror.First;
        if (a.Document == b.Document || a.Group == b.Group || a.Pane == null || a.Pane != b.Pane ||
            a.DocumentBounds != b.DocumentBounds || !a.DocumentBounds.Contains(a.Bounds) ||
            a.Bounds != b.Bounds || buttons.Select(x => x!.Runtime).Distinct().Count() != 4)
            return null;
        return primary with { Mirror = mirror };
    }

    internal static HoyoPair? MatchHoyoPair(OfficialLauncherProfile profile, Window host, HoyoButton? first, HoyoButton? second)
    {
        if (!IsHoyoPage(profile, host) || first == null || second == null || first.Pid != host.Pid ||
            first.Page != profile.SelectedGame || first.Runtime == second.Runtime ||
            first.Runtime.Length == 0 || second.Runtime.Length == 0 || first.Group.Length == 0 || first.Document.Length == 0 ||
            first.Bounds.IsEmpty || first.Bounds.Width <= 0 || first.Bounds.Height <= 0 ||
            first with { Runtime = second.Runtime } != second)
            return null;
        return new(host, first, second.Runtime);
    }
}
