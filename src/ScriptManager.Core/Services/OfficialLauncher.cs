using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Machine-local paths, never copied into catalog manifests or run reports.</summary>
public sealed record OfficialLauncherProfile(
    string LauncherPath, string ClientPath, string? UiLauncherPath = null,
    string[]? Arguments = null, string? ClientTitle = null, string? SelectedGame = null,
    string StartButton = "开始游戏", string UpdateButton = "更新", int TimeoutSeconds = 180,
    string? HelperPath = null, string[]? HelperArguments = null, string? HelperWorkingDirectory = null,
    bool CloseStartedClient = false, string? UiLauncherSha256 = null, string? StartupUpdateProbeSha256 = null,
    bool MatchHoyoButtonPair = false, string? WeGameEntrySha256 = null, bool HandoffForeground = false,
    EndfieldPage? EndfieldPage = null, WeGameVisual? WeGameVisual = null)
{
    public bool CloseOwnedLauncher { get; init; }
    public bool RecoverWaitingSilverLauncher { get; init; }
    public bool RecoverStaleApLauncher { get; init; }
    public bool RestartAfterSilverUpdate { get; init; }
    public bool CloseVerifiedNteClient { get; init; }
    public HoyoVisual? HoyoVisual { get; init; }
}

public static partial class OfficialLauncher
{
    private sealed record Game(string Client, string Launcher, string? SelectedGame = null, bool Python = false);

    private static readonly Dictionary<string, Game> Games = new(StringComparer.OrdinalIgnoreCase)
    {
        ["okww"] = new("Client-Win64-Shipping.exe", "launcher.exe", Python: true),
        ["ok-nte"] = new("HTGame.exe", "NTELauncher.exe", Python: true),
        ["zzz-od"] = new("ZenlessZoneZero.exe", "launcher.exe", "绝区零"),
        ["ok-spa"] = new("SilverPalaceClient-Win64-Shipping.exe", "launcher.exe", Python: true),
        ["ok-ap"] = new("AzurPromilia.exe", "launcher.exe", Python: true),
        ["m7a"] = new("StarRail.exe", "launcher.exe", "崩坏：星穹铁道"),
        ["ok-end-field"] = new("Endfield.exe", "launcher.exe", Python: true),
        ["custom-ok-nikke-cn"] = new("nikke.exe", "wegame.exe", "胜利女神：新的希望")
    };

    public static bool Supports(string id) => Games.ContainsKey(id);

    public static bool IsClient(string path)
    {
        var file = Path.GetFileName(path).TrimEnd(' ', '.');
        return Games.Values.Any(game => file.Equals(game.Client, StringComparison.OrdinalIgnoreCase)) ||
               file.Equals("Wuthering Waves.exe", StringComparison.OrdinalIgnoreCase) ||
               file.Equals("SilverPalaceLauncherCN.exe", StringComparison.OrdinalIgnoreCase) ||
               file.Equals("launcher_main.exe", StringComparison.OrdinalIgnoreCase) ||
               file.Equals("NTEGame.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static ResolvedScriptLaunch Prepare(string baseDirectory, ScriptManifest manifest, ResolvedScriptLaunch launch)
    {
        if (launch.Error != null) return launch;
        var folder = Path.Combine(baseDirectory, "custom", "official-launchers");
        var id = manifest.Id.ToLowerInvariant();
        if (!Games.TryGetValue(id, out var game))
        {
            // Alternative scripts are independent projects. Never substitute them for a configured CN account.
            var bound = id switch
            {
                "nkas" => "custom-ok-nikke-cn",
                "ok-sp" or "ok-sp-xicheng-z" or "maasp" => "ok-spa",
                "maaend" => "ok-end-field",
                _ => null
            };
            if (bound != null && File.Exists(Path.Combine(folder, bound + ".json")))
                return launch with { Error = "此助手未绑定当前官服账号，请使用已配置的助手。" };
            return launch;
        }

        var needsClient = manifest.RequiresOfficialClient || id == "custom-ok-nikke-cn" ||
            Regex.IsMatch(launch.Arguments, @"(?:^|\s)(?:-t|-e|--auto-start|--onedragon|--non-interactive)(?:[=\s]|$)");
        if (!needsClient && !Directory.Exists(folder)) return launch;
        var file = Path.Combine(folder, id + ".json");
        if (!File.Exists(file))
            return launch with { Error = $"缺少 {id} 的官方启动器绑定，已跳过该项。" };
        OfficialLauncherProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<OfficialLauncherProfile>(File.ReadAllText(file), AgentMessage.JsonOptions);
        }
        catch (JsonException)
        {
            return launch with { Error = $"无法读取 {id} 的官方启动器配置，请检查 JSON 格式。" };
        }
        if (Validate(id, profile) is { } error) return launch with { Error = error };
        if (game.Python || id == "custom-ok-nikke-cn")
        {
            // Apply the same attach-only entry point to checkout, packaged, default and single-task launches.
            var bootstrap = Path.Combine(baseDirectory, "custom", "attach-only", id + ".py");
            if (!File.Exists(bootstrap))
                return launch with { Error = $"缺少 {id} 的只连接模式脚本，未启动助手。" };
            if (!Path.GetFileName(launch.ExecutablePath).Equals("python.exe", StringComparison.OrdinalIgnoreCase))
                return launch with { Error = "无法确认助手的 Python 入口，请检查源码环境或 PyAppify 安装。" };
            const string prefix = "-X utf8 -u \"main.py\"";
            // CreateQueueRunManifest can replace the entire checkout command with task flags.
            var command = $"-I -B -X utf8 -u \"{bootstrap}\"";
            var tail = launch.Arguments.Trim();
            if (id == "custom-ok-nikke-cn")
            {
                // The CN helper only runs the daily routine. Accept the .py prefix added by
                // CustomScriptService or the registered Python command, never discard task options.
                var script = manifest.Source.Type == DownloadSourceType.Custom &&
                    Path.GetExtension(manifest.Executable).Equals(".py", StringComparison.OrdinalIgnoreCase);
                var expected = script ? $"-X utf8 -u \"{manifest.Executable}\"" : command;
                if (tail != expected && (script || tail.Length != 0))
                    return launch with { Arguments = "", DisplayArguments = "", Error = Localization.Loc.Get("WG_DailyOnly") };
                tail = "";
            }
            else if (tail.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                tail = tail[prefix.Length..].TrimStart();
            else if (manifest.Source.Type != DownloadSourceType.GitCheckout || !tail.StartsWith("-t ", StringComparison.Ordinal))
                return launch with { Error = "助手入口与已验证的 main.py 不符。" };
            tail = Regex.Replace(tail, @"(?i)(?:^|\s)--auto-start(?:[=\s]+(?:true|false|0|1))?(?=\s|$)", "").Trim();
            var args = command + (tail.Length == 0 ? "" : " " + tail);
            launch = launch with { Arguments = args, DisplayArguments = $"custom/attach-only/{id}.py {tail}".TrimEnd() };
        }
        else if (needsClient)
        {
            launch = PrepareSourceHelper(id, profile!, launch);
        }
        return launch with { OfficialLauncher = needsClient ? profile : null };
    }

    // The packaged HYP helpers can restart their client directly. A managed run uses the audited
    // attach-only source entry instead, preserving the catalog's setup UI and its queue identity.
    private static ResolvedScriptLaunch PrepareSourceHelper(string id, OfficialLauncherProfile profile, ResolvedScriptLaunch launch)
    {
        var python = profile.HelperPath;
        var cwd = profile.HelperWorkingDirectory;
        if (string.IsNullOrWhiteSpace(python) || string.IsNullOrWhiteSpace(cwd) ||
            !Path.IsPathFullyQualified(python) || !Path.IsPathFullyQualified(cwd) ||
            !string.Equals(Path.GetFullPath(python), Path.GetFullPath(Path.Combine(cwd, ".venv", "Scripts", "python.exe")),
                StringComparison.OrdinalIgnoreCase))
            return launch with { Error = "缺少已核实的只连接模式 Python 环境，未运行原安装包。" };
        var flags = profile.HelperArguments;
        var entry = flags?.LastOrDefault();
        if (string.IsNullOrWhiteSpace(entry) || !Path.IsPathFullyQualified(entry) || !File.Exists(entry))
            return launch with { Error = "未找到受管助手的源码入口。" };
        string args;
        if (id == "zzz-od" && flags is ["-I", "-B", "-u", "-X", "utf8", _] &&
            Path.GetFileName(entry) is "zzz-od.py" or "zzz_attach.py" &&
            launch.Arguments.Trim() is "--onedragon --close-game" or "--onedragon")
            args = $"-I -B -u -X utf8 \"{entry}\" --onedragon";
        else if (id == "m7a" && flags is ["-X", "utf8", _] &&
            string.Equals(Path.GetFullPath(entry), Path.GetFullPath(Path.Combine(cwd, "tools", "ok_manager.py")),
                StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(launch.Arguments, @"\A[a-z0-9_]+ --non-interactive(?: --after-finish Exit)?\z"))
            args = $"-X utf8 \"{entry}\" {launch.Arguments}";
        else
            return launch with { Error = "受管助手的入口、任务或账号参数与已核实的配置不符。" };
        return new(python, args, cwd, launch.EnvironmentVariables) { DisplayArguments = args.Replace(entry, Path.GetFileName(entry)) };
    }

    internal static string? Validate(string id, OfficialLauncherProfile? profile)
    {
        if (profile == null || !Games.TryGetValue(id, out var game)) return "找不到官方启动器绑定。";
        static bool Matches(string path, string file) =>
            !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
            string.Equals(Path.GetFileName(path), file, StringComparison.OrdinalIgnoreCase);
        if (!Matches(profile.ClientPath, game.Client) || !Matches(profile.LauncherPath, game.Launcher))
            return "绑定的启动器或游戏程序与当前游戏不符。";
        if (profile.WeGameEntrySha256 is { } entry &&
            (id != "custom-ok-nikke-cn" || !IsDigest(entry) ||
             !IsWeGameBrowser(profile) || !IsDigest(profile.UiLauncherSha256)))
            return "国服启动器需要已核实的 WeGame 专属入口和页面程序。";
        if (profile.WeGameVisual is { } weGame &&
            (profile.WeGameEntrySha256 == null || profile.StartButton != "启动" || !IsWeGameVisual(weGame)))
            return Localization.Loc.Get("WG_Binding");
        if (profile.HoyoVisual is { } hyp && (id != "zzz-od" || !IsHoyoVisual(profile, hyp)))
            return Localization.Loc.Get("HY_Binding");
        if (profile.EndfieldPage is { } page &&
            (id != "ok-end-field" || profile.Arguments is not ["--game=endfield", "--reason=4"] ||
             profile.StartButton != "开始游戏" || profile.UiLauncherPath is not { } view || !Matches(view, "Games.exe") ||
             !Version.TryParse(Path.GetDirectoryName(Path.GetRelativePath(Path.GetDirectoryName(profile.LauncherPath)!, view)), out _) ||
             !IsDigest(profile.UiLauncherSha256) || !IsEndfieldPage(page)))
            return Localization.Loc.Get("EF_Binding");
        if (profile.UiLauncherPath is { } ui)
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(profile.LauncherPath)) + Path.DirectorySeparatorChar;
            // Observe the versioned host. Only the root Launcher.exe can start the game.
            var versionFolder = string.IsNullOrWhiteSpace(ui) ? null : Path.GetDirectoryName(Path.GetRelativePath(root, ui));
            var versionedUi = ((id == "ok-spa" && Matches(ui, "SilverPalaceLauncherCN.exe")) ||
                (id == "okww" && Matches(ui, "launcher_main.exe") && profile.Arguments is ["--game", "Aki"])) &&
                Regex.IsMatch(versionFolder ?? "", @"\A[0-9]+(?:\.[0-9]+){3}\z") && Version.TryParse(versionFolder, out _);
            if (!(Matches(ui, game.Launcher) || (id is "zzz-od" or "m7a" && Matches(ui, "HYP.exe")) ||
                 versionedUi || (profile.WeGameEntrySha256 != null && IsWeGameBrowser(profile)) ||
                 (id == "ok-nte" && Matches(ui, "NTEGame.exe")) ||
                 (id == "ok-end-field" && Matches(ui, "Games.exe"))) ||
                !Path.GetFullPath(ui).StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return "启动器窗口程序必须属于同一官方启动器目录。";
        }
        if (profile.Arguments is { Length: > 0 } args && (id, args) is not
            (("ok-end-field", ["--game=endfield", "--reason=4"]) or ("okww", ["--game", "Aki"]) or
             ("m7a", ["--game=hkrpg_cn"]) or ("zzz-od", ["--game=nap_cn"])))
            return "官方启动器参数不匹配。";
        if (profile.SelectedGame != game.SelectedGame)
            return "共用启动器必须绑定当前游戏页。";
        if (profile.StartupUpdateProbeSha256 is { } digest &&
            (id != "okww" || profile.UiLauncherPath is not { } host || !Matches(host, "launcher_main.exe") ||
             !IsDigest(digest) || !IsDigest(profile.UiLauncherSha256)))
            return "鸣潮启动更新检查需要新版官方启动器及已核实的窗口程序和检查脚本指纹。";
        if (profile.StartButton is not ("开始游戏" or "启动游戏" or "进入游戏" or "开始" or "启动") ||
            profile.UpdateButton is not ("更新" or "更新游戏" or "立即更新" or "开始更新") ||
            profile.TimeoutSeconds is < 1 or > 1800)
            return "请检查官方启动器的按钮名称和等待时限。";
        return null;
    }

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    internal static bool MatchesLauncherDigest(string path, string? expected)
    {
        if (!IsDigest(expected)) return false;
        using var source = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(source)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}
