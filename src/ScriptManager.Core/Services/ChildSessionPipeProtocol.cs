using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AgentMessageType
{
    Ping,
    Pong,
    StartScript,
    StopScript,
    StopAll,
    Shutdown,
    Log,
    ScriptStarted,
    ScriptExited,
    Error,

    /// <summary>Agent → host: a run-report screenshot was saved (Frame* fields).</summary>
    Frame,

    /// <summary>Host → agent: take a run-report screenshot of ScriptId now.</summary>
    CaptureNow,

    /// <summary>Host → agent: sync known game window specs for session-wide borderless fitting.</summary>
    SyncGameWindows,

    /// <summary>Host → agent: press a Windows shortcut inside the Child Session (<see cref="AgentMessage.Shortcut"/>).</summary>
    SendShortcut,

    /// <summary>Host → agent: move the Child Session mouse by <see cref="AgentMessage.MouseDeltaX"/>/<see cref="AgentMessage.MouseDeltaY"/> (game mouse mode).</summary>
    MouseMove,

    /// <summary>Host → agent: start copying the session display into the shared frame buffer <see cref="AgentMessage.StreamName"/> (direct view).</summary>
    StartStream,

    /// <summary>Host → agent: stop the direct view stream.</summary>
    StopStream,

    /// <summary>Host → agent: start (<see cref="AgentMessage.Enabled"/> true) or stop reporting the session's frame rate.</summary>
    SetFpsReport,

    /// <summary>Agent → host: frames the session drew in the last second (<see cref="AgentMessage.FrameRate"/>).</summary>
    SessionFps,

    /// <summary>Agent → host: the GPU that drives the session's display (<see cref="AgentMessage.GpuName"/>).</summary>
    SessionGpu,

    /// <summary>
    /// Agent → host: the GPU the session's foreground app (the game) renders on (<see cref="AgentMessage.GpuName"/>;
    /// null when there is none).
    /// </summary>
    GameGpu,

    /// <summary>
    /// Agent → host: whether the session shows a mouse cursor (<see cref="AgentMessage.Enabled"/>). A game hides it
    /// while the mouse turns its camera and shows it in menus.
    /// </summary>
    SessionCursor,

    /// <summary>One-time release request for a client started by this agent.</summary>
    CloseClaimedClient,
    ClientCloseResult
}

/// <summary>Shortcuts the preview window can press inside the Child Session, where Alt+Tab and Win stay on the main desktop.</summary>
public static class ChildSessionShortcuts
{
    /// <summary>Ctrl+Alt+Tab: the window switcher, which stays open until a window is clicked.</summary>
    public const string WindowSwitcher = "WindowSwitcher";

    /// <summary>The Windows key: Start menu.</summary>
    public const string Start = "Start";
}

public sealed class AgentMessage
{
    public AgentMessageType Type { get; set; }
    public string? RequestId { get; set; }
    public DateTimeOffset? CloseBefore { get; set; }
    public bool? ClientIdle { get; set; }
    public bool? IdleAfterFailure { get; set; }

    /// <summary>SendShortcut: one of <see cref="ChildSessionShortcuts"/>.</summary>
    public string? Shortcut { get; set; }

    /// <summary>MouseMove: relative movement in mouse counts, as read from the main desktop's raw mouse input.</summary>
    public int? MouseDeltaX { get; set; }
    public int? MouseDeltaY { get; set; }

    /// <summary>StartStream: name of the shared frame buffer the host created (without the Global\ prefix).</summary>
    public string? StreamName { get; set; }

    /// <summary>SetFpsReport: whether to report the frame rate. SessionCursor: whether the cursor is visible.</summary>
    public bool? Enabled { get; set; }

    /// <summary>SessionFps: frames per second the session drew.</summary>
    public double? FrameRate { get; set; }

    /// <summary>SessionGpu: the GPU's name, as Windows reports it.</summary>
    public string? GpuName { get; set; }
    public string? ScriptId { get; set; }
    public string? Executable { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public Dictionary<string, string>? EnvironmentVariables { get; set; }
    public OfficialLauncherProfile? OfficialLauncher { get; set; }
    public bool? SupportsOfficialLauncher { get; set; }
    public DateTimeOffset? AssistantStartedAt { get; set; }
    public string? OutputEncoding { get; set; }
    public bool RequiresAdmin { get; set; }
    public LogLevelKind LogLevel { get; set; } = LogLevelKind.Info;
    public string? LogSource { get; set; }
    public string? Message { get; set; }
    public int ExitCode { get; set; }
    public bool WasCancelled { get; set; }
    public int AgentPid { get; set; }
    public uint SessionId { get; set; }
    public bool IsElevated { get; set; }

    /// <summary>Pong: the Windows account the agent runs as.</summary>
    public string? AccountName { get; set; }

    /// <summary>Pong: the agent runs as SYSTEM or another service account instead of the user.</summary>
    public bool IsServiceAccount { get; set; }

    // ---- run report screenshots ----

    /// <summary>StartScript: folder to save screenshots in; null = no screenshots.</summary>
    public string? CaptureDirectory { get; set; }
    public int CaptureIntervalMs { get; set; }
    public string? GameProcess { get; set; }
    public string? GameTitle { get; set; }

    /// <summary>StartScript: false = do not make an oversized game window borderless (see <see cref="GameWindowSpec.FitToScreen"/>).</summary>
    public bool? GameFitToScreen { get; set; }

    /// <summary>SyncGameWindows: known game windows from manifests and custom scripts.</summary>
    public List<GameWindowSpec>? GameWindows { get; set; }

    /// <summary>Frame: the saved screenshot.</summary>
    public int FrameSequence { get; set; }
    public DateTimeOffset? FrameTime { get; set; }
    public string? FrameKind { get; set; }
    public string? FrameFile { get; set; }
    public int FrameWidth { get; set; }
    public int FrameHeight { get; set; }
    public double FrameChange { get; set; }
    public string? FrameTitle { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string SerializeLine() => JsonSerializer.Serialize(this, JsonOptions);

    public static AgentMessage? DeserializeLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;
        return JsonSerializer.Deserialize<AgentMessage>(line, JsonOptions);
    }
}
