using System.Text.Json.Serialization;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExecutionSessionMode
{
    MainDesktop,
    ChildSession
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScriptAppAdapter
{
    None,
    Maa,
    MaaFramework,
    Baah,
    Alas,
    M9a,
    March7th
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DownloadSourceType
{
    GitHubRelease,
    DirectUrl,
    MirrorChyan,

    /// <summary>An existing install the user pointed at; nothing is downloaded.</summary>
    Local,

    /// <summary>A local git clone of the project's source, updated with git and pip.</summary>
    GitCheckout,

    /// <summary>
    /// A script the user added from their own file (.exe, .bat, .cmd, .ps1, .py); it is never
    /// downloaded or updated, and removing it leaves the file alone.
    /// </summary>
    Custom
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstallerType
{
    Auto,
    Archive,
    InnoSetup,
    Nsis,
    Msi,
    Executable,
    // Copy a versioned standalone binary to the catalog launcher path without executing it.
    PortableExecutable
}

public sealed class DownloadSource
{
    public DownloadSourceType Type { get; set; } = DownloadSourceType.GitHubRelease;

    /// <summary>GitHub repository in "owner/repo" format when Type is GitHubRelease.</summary>
    public string? Repo { get; set; }

    /// <summary>Direct download URL when Type is DirectUrl.</summary>
    public string? DirectUrl { get; set; }

    /// <summary>MirrorChyan resource id (rid) when Type is MirrorChyan, e.g. "okww".</summary>
    public string? ResourceId { get; set; }

    /// <summary>MirrorChyan update channel: stable, beta or alpha.</summary>
    public string? Channel { get; set; }

    /// <summary>Optional MirrorChyan os filter (win/linux/darwin). Leave empty for resources published without one.</summary>
    public string? Os { get; set; }

    /// <summary>Optional MirrorChyan arch filter (x86_64/aarch64). Leave empty for resources published without one.</summary>
    public string? Arch { get; set; }

    /// <summary>
    /// File extension used for the downloaded package when the source does not supply a file name
    /// (MirrorChyan download links carry none), e.g. ".7z".
    /// </summary>
    public string? PackageExtension { get; set; }

    /// <summary>
    /// Wildcard pattern(s) separated by '|' in priority order, e.g. "MAA-v*-win-x64.zip|*.7z".
    /// </summary>
    public string AssetPattern { get; set; } = "*.zip";

    public bool IncludePrereleases { get; set; }

    public InstallerType InstallerType { get; set; } = InstallerType.Auto;

    /// <summary>
    /// Optional silent installer arguments. Supports "{installDir}" placeholder.
    /// </summary>
    public string? SilentArgs { get; set; }

    /// <summary>
    /// When extracting archives, flatten a single top-level directory if present.
    /// </summary>
    public bool StripTopLevelDirectory { get; set; } = true;

    /// <summary>
    /// When no asset of the latest release matches <see cref="AssetPattern"/>, look back through this many
    /// older releases for one that does. Projects whose frontend and backend ship separately keep the
    /// installable frontend on an older release while the newest one only carries backend packages
    /// (for example Whimbox: <c>whimbox_app-setup-*.exe</c> on 3.2.2, a backend <c>.whl</c> on 3.2.3).
    /// 0 keeps the latest-release-only behaviour.
    /// </summary>
    public int AssetReleaseLookback { get; set; }
}

public sealed class ScriptManifest
{
    // Per-dispatch receipt only. Never attach a callback to the catalog, a profile or an IPC payload.
    [JsonIgnore]
    internal Action<DateTimeOffset>? AssistantStarted { get; private set; }

    [JsonIgnore]
    internal DailyAttemptScope? DispatchScope { get; private set; }

    [JsonIgnore]
    internal int? ProjectResetHour { get; private set; }

    [JsonIgnore]
    internal ProjectGameDay? RequestedDay { get; private set; }

    public ScriptManifest ForGameDay(ProjectGameDay day)
    {
        var copy = (ScriptManifest)MemberwiseClone();
        copy.RequestedDay = day;
        return copy;
    }

    internal ScriptManifest WithStartReceipt(Action<DateTimeOffset> handler, DailyAttemptScope? scope = null,
        int? projectResetHour = null)
    {
        var copy = (ScriptManifest)MemberwiseClone();
        copy.DispatchScope = scope;
        copy.ProjectResetHour = projectResetHour;
        copy.AssistantStarted = at =>
        {
            // Observing a receipt must not unwind Process.Start or the pipe reader.
            try { handler(at); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Progress unavailable ({0}).", ex.GetType().Name); }
        };
        return copy;
    }

    /// <summary>Only the queue requires a game window. Opening the assistant's settings does not.</summary>
    [JsonIgnore]
    internal bool RequiresOfficialClient { get; private set; }

    internal ScriptManifest ForOfficialClient()
    {
        // Preserve the resolved account and completion patterns, which are not serialized.
        var copy = (ScriptManifest)MemberwiseClone();
        copy.RequiresOfficialClient = true;
        return copy;
    }

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Dictionary<string, string>? NameI18n { get; set; }
    public Dictionary<string, string>? DescriptionI18n { get; set; }
    public string Category { get; set; } = "Automation";

    public string GetLocalizedName(AppLanguage? language = null)
        => ResolveLocalizedText(Name, NameI18n, language ?? Loc.CurrentLanguage);

    public string GetLocalizedDescription(AppLanguage? language = null)
        => ResolveLocalizedText(Description, DescriptionI18n, language ?? Loc.CurrentLanguage);

    private static string ResolveLocalizedText(string fallback, Dictionary<string, string>? map, AppLanguage language)
    {
        if (map is null || map.Count == 0)
            return fallback;

        var code = language.ToCode();
        foreach (var kv in map)
        {
            if (string.Equals(kv.Key, code, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                return kv.Value;
        }

        return fallback;
    }

    /// <summary>Icon file relative to the manifest's folder, e.g. "icons/m7a.webp" (from the project's Mirror酱 page).</summary>
    public string? Icon { get; set; }

    /// <summary>Full path of <see cref="Icon"/>; null when there is none.</summary>
    [JsonIgnore]
    public string? IconPath => string.IsNullOrWhiteSpace(Icon)
        ? null
        : Path.IsPathRooted(Icon)
            ? Icon
            : string.IsNullOrWhiteSpace(ManifestPath)
                ? null
                : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ManifestPath)!, Icon));
    public string? HomepageUrl { get; set; }

    /// <summary>Optional official site or documentation, separate from the GitHub repository.</summary>
    public string? OfficialWebsiteUrl { get; set; }

    [JsonIgnore]
    public Uri? OfficialWebsite => Uri.TryCreate(OfficialWebsiteUrl, UriKind.Absolute, out var uri) &&
                                   uri.Scheme == Uri.UriSchemeHttps
        ? uri
        : null;

    public NetdiskShareLinks? ShareLinks { get; set; }
    public DownloadSource Source { get; set; } = new();

    /// <summary>
    /// Download sources the user can choose from when adding the project, in display order.
    /// When empty, <see cref="Source"/> is the only one. A local install is always offered as well.
    /// </summary>
    public List<DownloadSource> Sources { get; set; } = new();

    public IReadOnlyList<DownloadSource> GetDownloadSources()
        => Sources.Count > 0 ? Sources : new[] { Source };

    /// <summary>Install directory, relative to app base directory or absolute.</summary>
    public string InstallDirectory { get; set; } = string.Empty;

    /// <summary>Executable path relative to InstallDirectory (or absolute).</summary>
    public string Executable { get; set; } = string.Empty;

    /// <summary>
    /// Optional file, relative to InstallDirectory, that holds the installed version of a project that updates
    /// itself or was added from an existing folder: an .exe/.dll (its product version), a .py
    /// (<c>__version__ = "..."</c>), a .json (its <c>version</c> field) or a text file (its first line).
    /// Without it only pyappify's app.json, a MaaFramework interface.json and assets/config/version.txt are read.
    /// </summary>
    public string? VersionFile { get; set; }

    /// <summary>
    /// Optional fallback executable paths relative to InstallDirectory (or absolute), checked in order
    /// when <see cref="Executable"/> is not present on disk (for projects that ship different launcher
    /// names across releases, such as OneDragon-RuntimeLauncher.exe vs OneDragon-Launcher.exe).
    /// </summary>
    public List<string> AlternateExecutables { get; set; } = new();

    public IReadOnlyList<string> GetExecutableCandidates()
    {
        var candidates = new List<string>(1 + AlternateExecutables.Count);
        void Add(string? candidate)
        {
            if (!string.IsNullOrWhiteSpace(candidate) &&
                !candidates.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(candidate);
            }
        }

        Add(Executable);
        foreach (var alt in AlternateExecutables)
        {
            Add(alt);
        }

        // ok-script projects packaged with pyappify ship either a setup installer (<name>.exe)
        // or a portable archive (<name>.cmd). Accept both launcher extensions automatically.
        if (IsOkScript && Source?.Type != DownloadSourceType.GitCheckout)
        {
            var snapshotCount = candidates.Count;
            for (var i = 0; i < snapshotCount; i++)
            {
                var candidate = candidates[i];
                if (Path.IsPathRooted(candidate)) continue;

                var ext = Path.GetExtension(candidate);
                if (string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase))
                    Add(Path.ChangeExtension(candidate, ".exe"));
                else if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
                    Add(Path.ChangeExtension(candidate, ".cmd"));
            }
        }

        return candidates;
    }

    /// <summary>Default launch arguments.</summary>
    public string Arguments { get; set; } = string.Empty;

    /// <summary>Optional working directory relative to InstallDirectory (or absolute).</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>
    /// Optional program the queue runs instead of <see cref="Executable"/> (relative to InstallDirectory or
    /// absolute), for projects whose GUI and unattended command line are separate programs.
    /// </summary>
    public string? QueueExecutable { get; set; }

    /// <summary>Arguments for the queue run; when null the queue uses <see cref="Arguments"/>.</summary>
    public string? QueueArguments { get; set; }

    /// <summary>Per-run M7A selection. Null retains automatic rotation detection.</summary>
    [JsonIgnore]
    public string? March7thAccount { get; set; }

    /// <summary>Skip desktop account rotation and post-run script overrides for a validated ADB run.</summary>
    [JsonIgnore]
    public bool March7thAdbRun { get; set; }

    /// <summary>
    /// Optional updater the queue runs before the project, for projects whose own launcher updates them but whose
    /// queue run starts the script directly and so skips that update (NKAS, #50).
    /// </summary>
    public QueueUpdateStep? QueueUpdate { get; set; }

    /// <summary>
    /// Optional regular expression for projects whose scheduler never exits on its own (such as Alas-based
    /// ones that wait for the next due task). When a line of the queue run's output matches, the queue
    /// stops the program and counts the run as finished successfully.
    /// </summary>
    public string? QueueCompletionPattern { get; set; }

    /// <summary>Time for normal cleanup after the completion line, before stopping a lingering queue run.</summary>
    public int QueueCompletionGraceSeconds { get; set; }

    /// <summary>
    /// The completion pattern in effect for this run: <see cref="QueueCompletionPattern"/> on the manifest
    /// built by <c>ManifestService.CreateQueueRunManifest</c>, null otherwise (e.g. the Start button).
    /// </summary>
    [JsonIgnore]
    public string? CompletionLogPattern { get; set; }

    /// <summary>
    /// Optional regular expression for a queue run's output saying the program will not do any work, such as
    /// MXU's 「任务启动失败: 没有启用的任务」 (#56): MXU then stays open instead of quitting, and the queue
    /// would wait on it forever. When a line matches, the queue stops the program and counts the run as failed.
    /// </summary>
    public string? QueueFailurePattern { get; set; }

    /// <summary>
    /// Let a script finish its own cleanup after a queue failure match. The normal timeout and manual
    /// cancellation still apply. By default the runner stops immediately on a match.
    /// </summary>
    public bool QueueWaitForExitOnFailure { get; set; }

    /// <summary>
    /// The failure pattern in effect for this run: <see cref="QueueFailurePattern"/> on the manifest built by
    /// <c>ManifestService.CreateQueueRunManifest</c>, null otherwise (e.g. the Start button).
    /// </summary>
    [JsonIgnore]
    public string? FailureLogPattern { get; set; }

    /// <summary>
    /// True when this manifest was prepared for an unattended queue / single-task run (as opposed to opening the
    /// project's GUI manually with the Start button).
    /// </summary>
    [JsonIgnore]
    public bool IsQueueRun { get; set; }

    /// <summary>
    /// The game window to screenshot for run reports, e.g. { "process": "StarRail.exe" }. Null when the
    /// game has no fixed window (only the project's own window is captured then).
    /// </summary>
    public GameWindowSpec? GameWindow { get; set; }

    /// <summary>
    /// Environment variables set for the program, e.g. { "PYTHONIOENCODING": "utf-8" } so a Python
    /// program writes UTF-8 to the redirected console instead of the system code page.
    /// </summary>
    public Dictionary<string, string>? EnvironmentVariables { get; set; }

    /// <summary>
    /// Encoding of the program's console output, e.g. "utf-8". Leave empty to use the system code page.
    /// </summary>
    public string? OutputEncoding { get; set; }

    /// <summary>
    /// The project is built on ok-script. Only these projects can be added from a local git clone of
    /// their source (they share ok-script's pyappify.yml / main.py / requirements.txt layout).
    /// </summary>
    public bool IsOkScript { get; set; }

    /// <summary>Require the repository owner and name during discovery when projects share a launcher.</summary>
    public bool RequireRepositoryMatch { get; set; }

    /// <summary>
    /// Adapter that prepares and restores app-specific configuration (such as MAA's gui.json or
    /// MaaFramework's maa_pi_config.json) when running unattended against desktop or emulator targets.
    /// </summary>
    public ScriptAppAdapter AppAdapter { get; set; } = ScriptAppAdapter.None;

    public bool RequiresAdmin { get; set; }

    /// <summary>Whether the app supports running against a PC desktop version of the game.</summary>
    public bool SupportsDesktop { get; set; } = true;

    public bool SupportsChildSession { get; set; }

    /// <summary>
    /// Whether the project launches its game through Steam. When running in a Windows Child Session,
    /// OK-Manager gracefully shuts down main-desktop Steam before the run and restores it silently afterward.
    /// </summary>
    public bool UsesSteam { get; set; }

    /// <summary>
    /// For projects that support both desktop and emulator targets: whether the desktop target is selected
    /// before the user picks targets. False for projects mainly run against emulators (MAA).
    /// </summary>
    public bool DesktopTargetEnabledByDefault { get; set; } = true;

    /// <summary>Whether the app supports running against Android emulator instances.</summary>
    public bool SupportsEmulator { get; set; }

    public ExecutionSessionMode DefaultSessionMode { get; set; } = ExecutionSessionMode.MainDesktop;

    /// <summary>Source manifest file path on disk (populated at load time).</summary>
    [JsonIgnore]
    public string? ManifestPath { get; set; }
}

public sealed class NetdiskShareLinks
{
    public string? Baidu { get; set; }
    public string? Quark { get; set; }
}

/// <summary>An updater run before a queue run; see <see cref="ScriptManifest.QueueUpdate"/>.</summary>
public sealed class QueueUpdateStep
{
    /// <summary>Program to run, relative to the install directory or absolute.</summary>
    public string Executable { get; set; } = string.Empty;

    public string Arguments { get; set; } = string.Empty;

    /// <summary>
    /// Optional "file:key" of a YAML setting (relative to the install directory) that turns the update off when
    /// it is <c>false</c>, so the project's own auto-update switch is respected, e.g. "config/deploy.yaml:AutoUpdate".
    /// </summary>
    public string? EnabledSetting { get; set; }

    /// <summary>The update is stopped after this long and the queue run goes ahead.</summary>
    public int TimeoutSeconds { get; set; } = 600;
}
