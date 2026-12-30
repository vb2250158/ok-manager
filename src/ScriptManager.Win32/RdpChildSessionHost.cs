using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Win32;

/// <summary>
/// Hosts a local loopback RDP Child Session (ConnectToChildSession = true via MSTSCLib / mstscax.dll)
/// inside a dedicated native WinForms window running on its own STA UI thread.
/// Supports Show/Hide preview without throttling DWM rendering in the child session.
/// </summary>
public sealed class RdpChildSessionHost : IDisposable
{
    // MsTscAx.MsTscAx.10 (MsRdpClient9NotSafeForScripting) is universally present on Win10/11
    // and supports IMsRdpExtendedSettings.set_Property("ConnectToChildSession", true).
    private const string FallbackRdpClsid = "8B918B82-7985-4C24-89DF-C33AD2BBFBCD";

    private Thread? _staThread;
    private RdpHostForm? _form;
    private readonly ManualResetEventSlim _formReady = new(false);
    private bool _disposed;
    private bool _isDisconnecting;
    private volatile bool _gameMouseAgentReady;

    public ChildSessionConnectionState State { get; private set; } = ChildSessionConnectionState.Disconnected;

    /// <summary>The disconnect reason of the last unexpected disconnect (e.g. 516: socket connect failed), or null.</summary>
    public int? LastDisconnectReason { get; private set; }

    /// <summary>RDP disconnect reason 516 (disconnectReasonSocketConnectFailed).</summary>
    public const int SocketConnectFailedReason = 516;
    public bool IsDesktopReady { get; private set; }
    public bool IsPreviewVisible { get; private set; }

    /// <summary>Whether the preview was shown when the connection last dropped, to restore it on reconnect.</summary>
    public bool WasPreviewVisibleAtDisconnect { get; private set; }

    public event Action<ChildSessionConnectionState, string>? StateChanged;
    public event Action<bool>? PreviewVisibilityChanged;

    /// <summary>The preview's Switch window / Start button was clicked (see <see cref="ChildSessionShortcuts"/>).</summary>
    public event Action<string>? ShortcutRequested;

    /// <summary>Game mouse mode read relative mouse movement for the agent to replay in the session (raised on the preview's UI thread).</summary>
    public event Action<int, int>? GameMouseMoved;

    /// <summary>Direct view was turned on (the shared frame buffer's name) or off (null) in the preview.</summary>
    public event Action<string?>? DirectViewStreamChanged;

    /// <summary>The preview's FPS display was turned on or off.</summary>
    public event Action<bool>? FpsDisplayChanged;


    private volatile bool _directViewPreferred = true;
    private volatile bool _fpsDisplayPreferred;

    /// <summary>
    /// The saved choices: direct view turns on, and the FPS display shows, by themselves whenever the agent is ready.
    /// Set before the preview opens.
    /// </summary>
    public void SetPreviewToggles(bool directView, bool fpsDisplay)
    {
        _directViewPreferred = directView;
        _fpsDisplayPreferred = fpsDisplay;
        if (_form is null || _form.IsDisposed)
            return;
        try { _form.BeginInvoke(() => _form.SetPreferredToggles(directView, fpsDisplay)); }
        catch { /* the form is closing */ }
    }

    private string? _sessionGpu;

    /// <summary>Shows the GPU that drives the session's display in the preview's title bar, before the resolution.</summary>
    public void ShowSessionGpu(string name)
    {
        var shortName = ShortenGpuName(name);
        _sessionGpu = shortName;
        if (_form is null || _form.IsDisposed)
            return;
        try { _form.BeginInvoke(() => _form.ShowSessionGpu(shortName)); }
        catch { /* the form is closing */ }
    }

    private string? _gameGpu;
    private bool _sessionCursorVisible;

    /// <summary>Whether the session shows a mouse cursor; the game mouse only locks the mouse while it does not.</summary>
    public void SetSessionCursorVisible(bool visible)
    {
        _sessionCursorVisible = visible;
        if (_form is null || _form.IsDisposed)
            return;
        try { _form.BeginInvoke(() => _form.SetSessionCursorVisible(visible)); }
        catch { /* the form is closing */ }
    }

    /// <summary>Shows the GPU the session's foreground app renders on (null: none) after the display's GPU.</summary>
    public void ShowGameGpu(string? name)
    {
        var shortName = name is null ? null : ShortenGpuName(name);
        _gameGpu = shortName;
        if (_form is null || _form.IsDisposed)
            return;
        try { _form.BeginInvoke(() => _form.ShowGameGpu(shortName)); }
        catch { /* the form is closing */ }
    }

    /// <summary>
    /// "NVIDIA GeForce RTX 4070 Ti" → "RTX 4070 Ti", "AMD Radeon RX 7900 XTX" → "Radeon RX 7900 XTX",
    /// "Intel(R) Arc(TM) A770 Graphics" → "Intel Arc A770 Graphics": the vendor goes, the model stays.
    /// </summary>
    public static string ShortenGpuName(string name)
    {
        var s = name.Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase);
        foreach (var prefix in new[] { "NVIDIA GeForce ", "NVIDIA ", "AMD " })
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                s = s[prefix.Length..];
                break;
            }
        }
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Shows the session's frame rate in the preview's title bar while the FPS display is on.</summary>
    public void ShowSessionFps(double fps)
    {
        if (_form is null || _form.IsDisposed)
            return;
        try { _form.BeginInvoke(() => _form.ShowSessionFps(fps)); }
        catch { /* the form is closing */ }
    }

    /// <summary>Tells the preview whether an agent can replay game mouse movement; without one the cursor is never locked.</summary>
    public void SetGameMouseAgentReady(bool ready)
    {
        _gameMouseAgentReady = ready;
        if (_form is null || _form.IsDisposed)
            return;
        try { _form.BeginInvoke(() => _form.SetGameMouseAgentReady(ready)); }
        catch { /* the form is closing */ }
    }

    public sealed record RdpLoopbackCredential(
        string UserName,
        string Password,
        bool SaveOnSuccess,
        string? LoadedFromTarget);

    public Task<RdpLoopbackCredential?> EnsureLoopbackCredentialAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (State == ChildSessionConnectionState.Connected && ChildSessionEnvironmentService.TryGetChildSessionId().HasValue)
        {
            return Task.FromResult<RdpLoopbackCredential?>(null);
        }

        if (TryReadSavedLoopbackCredential(out var savedUser, out var savedPass, out var target))
        {
            if (ShouldRejectBlankPassword(savedPass, IsBlankPasswordRemoteLogonBlocked()))
            {
                // A blank password saved while the policy was off no longer works: drop it.
                TryDeleteGenericCredential(ManagedLoopbackCredentialTarget);
                TryDeleteFallbackLoopbackCredential();
                throw new BlankPasswordBlockedException();
            }

            return Task.FromResult<RdpLoopbackCredential?>(
                new RdpLoopbackCredential(savedUser, savedPass, SaveOnSuccess: false, LoadedFromTarget: target));
        }

        var (domain, userName) = ResolveCurrentRdpUser();
        var fullUserName = string.IsNullOrWhiteSpace(domain) ? userName : $"{domain}\\{userName}";
        var (caption, message) = BuildCredentialPromptText(domain);

        return Task.Run<RdpLoopbackCredential?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prompted = PromptForLockedUserCredential(fullUserName, caption, message);
            if (prompted is null)
            {
                throw new OperationCanceledException("已取消 Windows 子会话登录。", cancellationToken);
            }

            if (ShouldRejectBlankPassword(prompted.Value.Password, IsBlankPasswordRemoteLogonBlocked()))
            {
                throw new BlankPasswordBlockedException();
            }

            return new RdpLoopbackCredential(
                prompted.Value.UserName,
                prompted.Value.Password,
                SaveOnSuccess: prompted.Value.Save,
                LoadedFromTarget: null);
        }, cancellationToken);
    }

    public Task ConnectAsync(
        int width,
        int height,
        bool matchPrimary,
        bool showPreview = false,
        CancellationToken cancellationToken = default,
        RdpLoopbackCredential? credential = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EnsureHostThread();

        _form!.BeginInvoke(() =>
        {
            try
            {
                _isDisconnecting = false;
                IsDesktopReady = false;
                UpdateState(ChildSessionConnectionState.Connecting, "正在连接本地回环 RDP 子会话...");

                var targetWidth = width;
                var targetHeight = height;
                if (matchPrimary || targetWidth <= 0 || targetHeight <= 0)
                {
                    var bounds = Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
                    targetWidth = bounds.Width;
                    targetHeight = bounds.Height;
                }

                var reused = _form.ConnectChildSession(targetWidth, targetHeight, showPreview, credential);
                IsPreviewVisible = showPreview;
                PreviewVisibilityChanged?.Invoke(showPreview);
                if (reused)
                {
                    IsDesktopReady = true;
                    UpdateState(ChildSessionConnectionState.Connected, "复用已连接的本地回环 RDP 子会话。");
                }
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                UpdateState(ChildSessionConnectionState.Error, $"RDP 连接错误: {ex.Message}");
                tcs.TrySetException(ex);
            }
        });

        return tcs.Task.WaitAsync(cancellationToken);
    }

    public Task DisconnectAsync()
    {
        if (_form is null || _form.IsDisposed)
        {
            UpdateState(ChildSessionConnectionState.Disconnected, "Disconnected.");
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _form.BeginInvoke(() =>
            {
                try
                {
                    _isDisconnecting = true;
                    IsDesktopReady = false;
                    _form.DisconnectChildSession();
                    IsPreviewVisible = false;
                    PreviewVisibilityChanged?.Invoke(false);
                    UpdateState(ChildSessionConnectionState.Disconnected, "Child Session disconnected.");
                }
                catch (Exception ex)
                {
                    UpdateState(ChildSessionConnectionState.Error, $"Disconnect error: {ex.Message}");
                }
                finally
                {
                    tcs.TrySetResult();
                }
            });
        }
        catch
        {
            tcs.TrySetResult();
        }

        return tcs.Task;
    }

    public void SetPreviewVisible(bool visible)
    {
        if (_form is null || _form.IsDisposed)
            return;

        _form.BeginInvoke(() =>
        {
            _form.SetPreviewVisible(visible);
            IsPreviewVisible = visible;
            PreviewVisibilityChanged?.Invoke(visible);
        });
    }

    private void EnsureHostThread()
    {
        if (_staThread is { IsAlive: true } && _form is { IsDisposed: false })
            return;

        _formReady.Reset();
        _staThread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var clsid = ResolveBestRdpClsid();
            _form = new RdpHostForm(clsid);
            _form.DiagnosticLog += msg => UpdateState(State, msg);
            _form.RdpConnected += () => UpdateState(ChildSessionConnectionState.Connected, "本地回环 RDP 子会话已连接。");
            _form.RdpLoginComplete += () =>
            {
                IsDesktopReady = true;
                UpdateState(ChildSessionConnectionState.Connected, "子会话桌面已就绪。");
            };
            _form.RdpDisconnected += (reason, extReason, desc) =>
            {
                IsDesktopReady = false;
                WasPreviewVisibleAtDisconnect = IsPreviewVisible;
                IsPreviewVisible = false;
                PreviewVisibilityChanged?.Invoke(false);
                var detail = string.IsNullOrWhiteSpace(desc)
                    ? $"错误码 {reason} / 扩展码 {extReason}"
                    : $"错误码 {reason} / 扩展码 {extReason}: {desc}";
                var msg = _isDisconnecting
                    ? "子会话已断开连接。"
                    : $"子会话已断开（{detail}）。";
                LastDisconnectReason = _isDisconnecting ? null : reason;
                UpdateState(ChildSessionConnectionState.Disconnected, msg);
                if (!_isDisconnecting && reason == SocketConnectFailedReason)
                {
                    // Log what to check: the Child Session never reached the Remote Desktop service.
                    string state;
                    try { state = ChildSessionEnvironmentService.DescribeRdpServiceState(); }
                    catch (Exception ex) { state = ex.Message; }
                    UpdateState(ChildSessionConnectionState.Disconnected, $"连接失败诊断：{state}");
                }
            };
            _form.RdpFatalError += code =>
            {
                IsDesktopReady = false;
                UpdateState(ChildSessionConnectionState.Error, $"RDP 严重错误（错误码 {code}）。");
            };
            _form.ShortcutRequested += shortcut => ShortcutRequested?.Invoke(shortcut);
            _form.GameMouseMoved += (dx, dy) => GameMouseMoved?.Invoke(dx, dy);
            _form.DirectViewStreamChanged += name => DirectViewStreamChanged?.Invoke(name);
            _form.FpsDisplayChanged += enabled => FpsDisplayChanged?.Invoke(enabled);
            _form.SetPreferredToggles(_directViewPreferred, _fpsDisplayPreferred);
            if (_sessionGpu is not null) _form.ShowSessionGpu(_sessionGpu);
            if (_gameGpu is not null) _form.ShowGameGpu(_gameGpu);
            _form.SetSessionCursorVisible(_sessionCursorVisible);
            _form.SetGameMouseAgentReady(_gameMouseAgentReady);
            _form.UserHidPreview += () =>
            {
                IsPreviewVisible = false;
                PreviewVisibilityChanged?.Invoke(false);
            };

            // Force handle creation before signaling ready
            _ = _form.Handle;
            _formReady.Set();

            Application.Run(_form);
        })
        {
            IsBackground = true,
            Name = "ChildSession-RDP-STA"
        };

        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
        _formReady.Wait(TimeSpan.FromSeconds(10));
    }

    private void UpdateState(ChildSessionConnectionState state, string message)
    {
        State = state;
        StateChanged?.Invoke(state, message);
    }

    private static string ResolveBestRdpClsid()
    {
        // Prefer MsTscAx.MsTscAx.10 / 11 / 12 (MsRdpClient9..11 NotSafeForScripting)
        string[] progIds = ["MsTscAx.MsTscAx.10", "MsTscAx.MsTscAx.11", "MsTscAx.MsTscAx.12", "MsTscAx.MsTscAx.9"];
        foreach (var progId in progIds)
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey($@"{progId}\CLSID");
                if (key?.GetValue(null) is string clsid && !string.IsNullOrWhiteSpace(clsid))
                {
                    return clsid.Trim('{', '}');
                }
            }
            catch
            {
                // Continue probing.
            }
        }
        return FallbackRdpClsid;
    }

    /// <summary>
    /// Resolves the RDP-compatible (Domain, UserName) for the current interactive Windows user.
    /// Handles Microsoft Accounts (MicrosoftAccount\email), Entra ID (AzureAD\upn), AD domain, and local accounts.
    /// </summary>
    public static (string? Domain, string UserName) ResolveCurrentRdpUser()
    {
        var rawUserName = Environment.UserName;
        var rawDomain = Environment.UserDomainName;

        var (isInternetIdentity, provider, principal) = TryGetInternetUserInfo(rawUserName);
        var upn = isInternetIdentity ? null : TryGetUserPrincipalName();

        return FormatRdpUser(isInternetIdentity, provider, principal, upn, rawDomain, rawUserName);
    }

    public static (string? Domain, string UserName) FormatRdpUser(
        bool isInternetIdentity,
        string? internetProvider,
        string? internetPrincipal,
        string? upn,
        string? userDomain,
        string userName)
    {
        if (isInternetIdentity && !string.IsNullOrWhiteSpace(internetPrincipal))
        {
            var provider = string.IsNullOrWhiteSpace(internetProvider) ? null : internetProvider.Trim();
            return (provider, internetPrincipal.Trim());
        }

        if (!string.IsNullOrWhiteSpace(upn) &&
            string.Equals(userDomain?.Trim(), "AzureAD", StringComparison.OrdinalIgnoreCase))
        {
            return ("AzureAD", upn.Trim());
        }

        var domain = string.IsNullOrWhiteSpace(userDomain) ? null : userDomain.Trim();
        var cleanUser = userName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(domain) && !string.IsNullOrWhiteSpace(upn))
        {
            return (null, upn.Trim());
        }

        return (domain, cleanUser);
    }

    private static (bool IsInternetIdentity, string? Provider, string? Principal) TryGetInternetUserInfo(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
            return (false, null, null);

        var buf = IntPtr.Zero;
        try
        {
            const uint NERR_Success = 0;
            if (NetUserGetInfo(null, userName, 24, out buf) != NERR_Success || buf == IntPtr.Zero)
                return (false, null, null);

            var info = Marshal.PtrToStructure<USER_INFO_24>(buf);
            return (info.InternetIdentity, info.InternetProviderName, info.InternetPrincipalName);
        }
        catch
        {
            return (false, null, null);
        }
        finally
        {
            if (buf != IntPtr.Zero)
                _ = NetApiBufferFree(buf);
        }
    }

    private static string? TryGetUserPrincipalName()
    {
        try
        {
            const int NameUserPrincipal = 8;
            uint size = 256;
            var sb = new System.Text.StringBuilder((int)size);
            if (GetUserNameExW(NameUserPrincipal, sb, ref size) != 0 && sb.Length > 0)
            {
                return sb.ToString();
            }

            if (size > sb.Capacity && size <= 4096)
            {
                sb = new System.Text.StringBuilder((int)size);
                if (GetUserNameExW(NameUserPrincipal, sb, ref size) != 0 && sb.Length > 0)
                {
                    return sb.ToString();
                }
            }
        }
        catch
        {
            // Ignore when UPN is unavailable (e.g., local or Microsoft accounts).
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_24
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool InternetIdentity;
        public uint Flags;
        public string? InternetProviderName;
        public string? InternetPrincipalName;
        public IntPtr UserSid;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint NetUserGetInfo(string? servername, string username, uint level, out IntPtr bufptr);

    [DllImport("netapi32.dll")]
    private static extern uint NetApiBufferFree(IntPtr buffer);

    [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern byte GetUserNameExW(int nameFormat, System.Text.StringBuilder lpNameBuffer, ref uint nSize);

    private const string ManagedLoopbackCredentialTarget = "ok-script/child-session/localhost";
    private const string FallbackLoopbackCredentialTarget = "local-dpapi-fallback";
    private static readonly string[] SavedLoopbackCredentialTargets = ["TERMSRV/localhost", ManagedLoopbackCredentialTarget];
    private static readonly byte[] FallbackDpapiEntropy = Encoding.UTF8.GetBytes("OK-Manager.ChildSession.Loopback.v1");

    private static string DefaultFallbackCredentialFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OK-Manager",
            "child-session-cred.bin");

    /// <summary>
    /// True when Windows only allows blank-password local accounts to sign in at the console
    /// (Local Security Policy "Accounts: Limit local account use of blank passwords to console
    /// logon only", HKLM\SYSTEM\CurrentControlSet\Control\Lsa\LimitBlankPasswordUse). The Child
    /// Session is a loopback RDP logon, so such accounts are refused while this is on. Windows
    /// treats a missing value as on.
    /// </summary>
    public static bool IsBlankPasswordRemoteLogonBlocked()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Lsa");
            return EvaluateLimitBlankPasswordUseValue(key?.GetValue("LimitBlankPasswordUse"));
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Writes LimitBlankPasswordUse. Allowing blank-password remote logons lets passwordless
    /// local accounts start the Child Session, but also lets other devices on the network sign
    /// in to them over SMB and other network logons, so only call it after the user agreed.
    /// Requires administrator rights; takes effect without a restart.
    /// </summary>
    public static void SetBlankPasswordRemoteLogonAllowed(bool allowed)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Lsa", writable: true)
            ?? throw new InvalidOperationException(@"HKLM\SYSTEM\CurrentControlSet\Control\Lsa not found.");
        key.SetValue("LimitBlankPasswordUse", allowed ? 0 : 1, RegistryValueKind.DWord);
    }

    public static bool EvaluateLimitBlankPasswordUseValue(object? rawValue) => rawValue switch
    {
        int value => value != 0,
        _ => true
    };

    public static bool ShouldRejectBlankPassword(string? password, bool blankPasswordRemoteLogonBlocked)
        => string.IsNullOrEmpty(password) && blankPasswordRemoteLogonBlocked;

    private static bool TryReadSavedLoopbackCredential(out string userName, out string password, out string matchedTarget)
    {
        foreach (var target in SavedLoopbackCredentialTargets)
        {
            // Only our own entry may hold a blank password (saved for a passwordless account).
            if (TryReadGenericCredential(target, out userName, out password,
                    allowEmptyPassword: target == ManagedLoopbackCredentialTarget))
            {
                matchedTarget = target;
                return true;
            }
        }

        if (TryReadFallbackLoopbackCredential(out userName, out password))
        {
            matchedTarget = FallbackLoopbackCredentialTarget;
            return true;
        }

        userName = string.Empty;
        password = string.Empty;
        matchedTarget = string.Empty;
        return false;
    }

    public static (string Caption, string Message) BuildCredentialPromptText(string? domain)
    {
        if (string.Equals(domain?.Trim(), "MicrosoftAccount", StringComparison.OrdinalIgnoreCase))
        {
            return (Loc.Get("Child_CredCaptionMicrosoft"), Loc.Get("Child_CredMessageMicrosoft"));
        }

        if (string.Equals(domain?.Trim(), "AzureAD", StringComparison.OrdinalIgnoreCase))
        {
            return (Loc.Get("Child_CredCaptionAzureAd"), Loc.Get("Child_CredMessageAzureAd"));
        }

        return (Loc.Get("Child_CredCaptionLocal"), Loc.Get("Child_CredMessageLocal"));
    }

    private static (string UserName, string Password, bool Save)? PromptForLockedUserCredential(
        string lockedUserName,
        string caption,
        string message)
    {
        const uint CREDUIWIN_GENERIC = 0x00000001;
        const uint CREDUIWIN_CHECKBOX = 0x00000002;
        const uint CREDUIWIN_IN_CRED_ONLY = 0x00000020;
        const uint ERROR_SUCCESS = 0;
        const uint ERROR_CANCELLED = 1223;

        IntPtr inAuthBuffer = IntPtr.Zero;
        uint inAuthBufferSize = 0;
        IntPtr outAuthBuffer = IntPtr.Zero;
        uint outAuthBufferSize = 0;

        try
        {
            if (!string.IsNullOrWhiteSpace(lockedUserName))
            {
                CredPackAuthenticationBufferW(0, lockedUserName, string.Empty, IntPtr.Zero, ref inAuthBufferSize);
                if (inAuthBufferSize > 0)
                {
                    inAuthBuffer = Marshal.AllocHGlobal((int)inAuthBufferSize);
                    if (!CredPackAuthenticationBufferW(0, lockedUserName, string.Empty, inAuthBuffer, ref inAuthBufferSize))
                    {
                        Marshal.FreeHGlobal(inAuthBuffer);
                        inAuthBuffer = IntPtr.Zero;
                        inAuthBufferSize = 0;
                    }
                }
            }

            var uiInfo = new CREDUI_INFO
            {
                cbSize = Marshal.SizeOf<CREDUI_INFO>(),
                hwndParent = IntPtr.Zero,
                pszCaptionText = caption,
                pszMessageText = message,
                hbmBanner = IntPtr.Zero
            };

            uint authPackage = 0;
            bool save = true;
            uint flags = CREDUIWIN_GENERIC | CREDUIWIN_CHECKBOX;
            if (inAuthBuffer != IntPtr.Zero && inAuthBufferSize > 0)
            {
                flags |= CREDUIWIN_IN_CRED_ONLY;
            }

            uint result = CredUIPromptForWindowsCredentialsW(
                ref uiInfo,
                0,
                ref authPackage,
                inAuthBuffer,
                inAuthBufferSize,
                out outAuthBuffer,
                out outAuthBufferSize,
                ref save,
                flags);

            if (result == ERROR_CANCELLED)
            {
                return null;
            }

            if (result != ERROR_SUCCESS || outAuthBuffer == IntPtr.Zero || outAuthBufferSize == 0)
            {
                throw new InvalidOperationException($"Windows 凭据对话框失败 (错误码 {result})。");
            }

            uint userLen = 512;
            uint domainLen = 256;
            uint passLen = 512;
            var userSb = new System.Text.StringBuilder((int)userLen);
            var domainSb = new System.Text.StringBuilder((int)domainLen);
            var passSb = new System.Text.StringBuilder((int)passLen);

            if (!CredUnPackAuthenticationBufferW(
                0,
                outAuthBuffer,
                outAuthBufferSize,
                userSb,
                ref userLen,
                domainSb,
                ref domainLen,
                passSb,
                ref passLen))
            {
                throw new InvalidOperationException($"解析 Windows 凭据失败 (错误码 {Marshal.GetLastWin32Error()})。");
            }

            var finalUser = !string.IsNullOrWhiteSpace(lockedUserName)
                ? lockedUserName
                : (domainSb.Length > 0 ? $"{domainSb}\\{userSb}" : userSb.ToString());

            return (finalUser, passSb.ToString(), save);
        }
        finally
        {
            if (inAuthBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(inAuthBuffer);
            }

            if (outAuthBuffer != IntPtr.Zero)
            {
                if (outAuthBufferSize > 0)
                {
                    var zeros = new byte[outAuthBufferSize];
                    Marshal.Copy(zeros, 0, outAuthBuffer, zeros.Length);
                }
                CoTaskMemFree(outAuthBuffer);
            }
        }
    }

    private static bool TryWriteGenericCredential(string target, string userName, string password)
    {
        // A blank password is allowed: it is saved for a passwordless local account when
        // Windows permits blank-password remote logons.
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(userName) || password is null)
            return false;

        const uint CRED_TYPE_GENERIC = 1;
        const uint CRED_PERSIST_LOCAL_MACHINE = 2;

        var passwordBytes = System.Text.Encoding.Unicode.GetBytes(password);
        var blobPtr = Marshal.AllocHGlobal(Math.Max(passwordBytes.Length, 1));
        try
        {
            Marshal.Copy(passwordBytes, 0, blobPtr, passwordBytes.Length);
            var cred = new CREDENTIAL
            {
                Flags = 0,
                Type = CRED_TYPE_GENERIC,
                TargetName = target,
                Comment = "OK-Manager Child Session loopback credential",
                CredentialBlobSize = (uint)passwordBytes.Length,
                CredentialBlob = passwordBytes.Length > 0 ? blobPtr : IntPtr.Zero,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                AttributeCount = 0,
                Attributes = IntPtr.Zero,
                TargetAlias = null,
                UserName = userName
            };

            return CredWriteW(ref cred, 0);
        }
        finally
        {
            var zeros = new byte[passwordBytes.Length];
            Marshal.Copy(zeros, 0, blobPtr, zeros.Length);
            Marshal.FreeHGlobal(blobPtr);
        }
    }

    private static bool TryDeleteGenericCredential(string target)
    {
        const uint CRED_TYPE_GENERIC = 1;
        return CredDeleteW(target, CRED_TYPE_GENERIC, 0);
    }

    /// <summary>
    /// Saves the loopback credential encrypted with LocalMachine DPAPI (with app-specific entropy
    /// and a user-only NTFS ACL) when Windows Credential Manager (CredWriteW) fails, e.g. error 1312
    /// (ERROR_NO_SUCH_LOGON_SESSION) under Task Scheduler or restricted elevated tokens.
    /// </summary>
    public static bool TryWriteFallbackLoopbackCredential(string userName, string password, string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(userName) || password is null)
            return false;

        var path = string.IsNullOrWhiteSpace(filePath) ? DefaultFallbackCredentialFilePath : filePath;
        byte[]? plainBytes = null;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            plainBytes = JsonSerializer.SerializeToUtf8Bytes(new FallbackCredentialPayload(userName, password));
            var encrypted = ProtectLocalMachine(plainBytes, FallbackDpapiEntropy);
            if (encrypted is null)
                return false;

            File.WriteAllBytes(path, encrypted);
            TryRestrictFileToCurrentUserAndAdmins(path);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (plainBytes is not null)
                Array.Clear(plainBytes);
        }
    }

    public static bool TryReadFallbackLoopbackCredential(out string userName, out string password, string? filePath = null)
    {
        userName = string.Empty;
        password = string.Empty;

        var path = string.IsNullOrWhiteSpace(filePath) ? DefaultFallbackCredentialFilePath : filePath;
        if (!File.Exists(path))
            return false;

        byte[]? plainBytes = null;
        try
        {
            var encrypted = File.ReadAllBytes(path);
            plainBytes = UnprotectLocalMachine(encrypted, FallbackDpapiEntropy);
            if (plainBytes is null)
                return false;

            var payload = JsonSerializer.Deserialize<FallbackCredentialPayload>(plainBytes);
            if (payload is null || string.IsNullOrWhiteSpace(payload.UserName) || payload.Password is null)
                return false;

            userName = payload.UserName;
            password = payload.Password;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (plainBytes is not null)
                Array.Clear(plainBytes);
        }
    }

    public static bool TryDeleteFallbackLoopbackCredential(string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? DefaultFallbackCredentialFilePath : filePath;
        try
        {
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record FallbackCredentialPayload(string UserName, string Password);

    private static void TryRestrictFileToCurrentUserAndAdmins(string path)
    {
        try
        {
            var fileInfo = new FileInfo(path);
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var currentUserSid = WindowsIdentity.GetCurrent().User;
            if (currentUserSid is not null)
            {
                security.AddAccessRule(new FileSystemAccessRule(
                    currentUserSid,
                    FileSystemRights.FullControl,
                    AccessControlType.Allow));
            }
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                AccessControlType.Allow));

            fileInfo.SetAccessControl(security);
        }
        catch
        {
            // Best-effort ACL tightening; file already resides inside the user's LocalAppData profile.
        }
    }

    private static byte[]? ProtectLocalMachine(byte[] data, byte[] entropy)
    {
        const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;
        const uint CRYPTPROTECT_LOCAL_MACHINE = 0x4;

        var dataPtr = Marshal.AllocHGlobal(Math.Max(data.Length, 1));
        var entropyPtr = Marshal.AllocHGlobal(Math.Max(entropy.Length, 1));
        var outBlob = new DATA_BLOB();
        try
        {
            if (data.Length > 0) Marshal.Copy(data, 0, dataPtr, data.Length);
            if (entropy.Length > 0) Marshal.Copy(entropy, 0, entropyPtr, entropy.Length);

            var inBlob = new DATA_BLOB { cbData = (uint)data.Length, pbData = dataPtr };
            var entBlob = new DATA_BLOB { cbData = (uint)entropy.Length, pbData = entropyPtr };
            if (!CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN | CRYPTPROTECT_LOCAL_MACHINE, out outBlob) ||
                outBlob.pbData == IntPtr.Zero || outBlob.cbData == 0)
            {
                return null;
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(dataPtr);
            Marshal.FreeHGlobal(entropyPtr);
            if (outBlob.pbData != IntPtr.Zero)
                _ = LocalFree(outBlob.pbData);
        }
    }

    private static byte[]? UnprotectLocalMachine(byte[] encrypted, byte[] entropy)
    {
        const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;

        var dataPtr = Marshal.AllocHGlobal(Math.Max(encrypted.Length, 1));
        var entropyPtr = Marshal.AllocHGlobal(Math.Max(entropy.Length, 1));
        var outBlob = new DATA_BLOB();
        try
        {
            if (encrypted.Length > 0) Marshal.Copy(encrypted, 0, dataPtr, encrypted.Length);
            if (entropy.Length > 0) Marshal.Copy(entropy, 0, entropyPtr, entropy.Length);

            var inBlob = new DATA_BLOB { cbData = (uint)encrypted.Length, pbData = dataPtr };
            var entBlob = new DATA_BLOB { cbData = (uint)entropy.Length, pbData = entropyPtr };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN, out outBlob) ||
                outBlob.pbData == IntPtr.Zero || outBlob.cbData == 0)
            {
                return null;
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(dataPtr);
            Marshal.FreeHGlobal(entropyPtr);
            if (outBlob.pbData != IntPtr.Zero)
                _ = LocalFree(outBlob.pbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public uint cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static bool TryReadGenericCredential(string target, out string userName, out string password, bool allowEmptyPassword = false)
    {
        userName = string.Empty;
        password = string.Empty;

        const uint CRED_TYPE_GENERIC = 1;
        const uint CRED_TYPE_DOMAIN_PASSWORD = 2;

        foreach (var credType in new[] { CRED_TYPE_GENERIC, CRED_TYPE_DOMAIN_PASSWORD })
        {
            if (!CredReadW(target, credType, 0, out var credPtr) || credPtr == IntPtr.Zero)
                continue;

            try
            {
                var cred = Marshal.PtrToStructure<CREDENTIAL>(credPtr);
                userName = cred.UserName ?? string.Empty;
                if (cred.CredentialBlob != IntPtr.Zero && cred.CredentialBlobSize > 0)
                {
                    var bytes = new byte[cred.CredentialBlobSize];
                    Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
                    // Windows Credential Manager stores Generic/Domain passwords as UTF-16LE (or UTF-8 if odd length).
                    password = (bytes.Length % 2 == 0)
                        ? System.Text.Encoding.Unicode.GetString(bytes).TrimEnd('\0')
                        : System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                }
                return !string.IsNullOrWhiteSpace(userName) && (allowEmptyPassword || !string.IsNullOrEmpty(password));
            }
            finally
            {
                CredFree(credPtr);
            }
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        public string? TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDUI_INFO
    {
        public int cbSize;
        public IntPtr hwndParent;
        public string? pszMessageText;
        public string? pszCaptionText;
        public IntPtr hbmBanner;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string target, uint type, uint reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW([In] ref CREDENTIAL userCredential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint CredUIPromptForWindowsCredentialsW(
        ref CREDUI_INFO pUiInfo,
        uint dwAuthError,
        ref uint pulAuthPackage,
        IntPtr pvInAuthBuffer,
        uint ulInAuthBufferSize,
        out IntPtr ppvOutAuthBuffer,
        out uint pulOutAuthBufferSize,
        [MarshalAs(UnmanagedType.Bool)] ref bool pfSave,
        uint dwFlags);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredPackAuthenticationBufferW(
        uint dwFlags,
        string pszUserName,
        string pszPassword,
        IntPtr pPackedCredentials,
        ref uint pcbPackedCredentials);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredUnPackAuthenticationBufferW(
        uint dwFlags,
        IntPtr pAuthBuffer,
        uint cbAuthBuffer,
        System.Text.StringBuilder pszUserName,
        ref uint pcchMaxUserName,
        System.Text.StringBuilder pszDomainName,
        ref uint pcchMaxDomainName,
        System.Text.StringBuilder pszPassword,
        ref uint pcchMaxPassword);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private static readonly uint[] SupportedRdpZoomSteps = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    private static void ApplyWindowCornerPreference(IntPtr hwnd, bool rounded)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
            int pref = rounded ? 2 : 1; // DWMWCP_ROUND : DWMWCP_DONOTROUND
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch
        {
            // Ignore on Windows 10.
        }
    }

    /// <summary>
    /// Decides whether to use RDP SmartSizing (for downscaling / 1:1) or ExtendedSettings ZoomLevel
    /// (for upscaling above DesktopWidth x DesktopHeight, since mstscax SmartSizing only scales down).
    /// </summary>
    public static (bool UseSmartSizing, uint ZoomLevel) ComputeRdpScaling(Size containerSize, int desktopWidth, int desktopHeight)
    {
        if (containerSize.Width <= 0 || containerSize.Height <= 0 || desktopWidth <= 0 || desktopHeight <= 0)
            return (true, 100u);

        if (containerSize.Width <= desktopWidth && containerSize.Height <= desktopHeight)
            return (true, 100u);

        var scale = Math.Min(
            (double)containerSize.Width / desktopWidth,
            (double)containerSize.Height / desktopHeight);
        var zoomPercent = (uint)Math.Clamp(Math.Floor(scale * 100.0), 100, 500);
        return (zoomPercent <= 100u, zoomPercent);
    }

    /// <summary>
    /// Computes the centered aspect-ratio-preserving bounds for the RDP ActiveX control inside its host panel.
    /// </summary>
    public static Rectangle ComputeScaledViewportBounds(Size containerSize, int desktopWidth, int desktopHeight)
    {
        if (containerSize.Width <= 0 || containerSize.Height <= 0)
            return Rectangle.Empty;
        if (desktopWidth <= 0 || desktopHeight <= 0)
            return new Rectangle(Point.Empty, containerSize);

        var (useSmartSizing, zoomLevel) = ComputeRdpScaling(containerSize, desktopWidth, desktopHeight);
        int width;
        int height;
        if (!useSmartSizing)
        {
            // Match exact integer ZoomLevel pixel dimensions so mstscax never draws light-grey edge padding.
            width = Math.Clamp((int)Math.Floor(desktopWidth * (zoomLevel / 100.0)), 1, containerSize.Width);
            height = Math.Clamp((int)Math.Floor(desktopHeight * (zoomLevel / 100.0)), 1, containerSize.Height);
        }
        else
        {
            var scale = Math.Min(
                (double)containerSize.Width / desktopWidth,
                (double)containerSize.Height / desktopHeight);
            width = Math.Clamp((int)Math.Round(desktopWidth * scale), 1, containerSize.Width);
            height = Math.Clamp((int)Math.Round(desktopHeight * scale), 1, containerSize.Height);
        }
        var x = (containerSize.Width - width) / 2;
        var y = (containerSize.Height - height) / 2;
        return new Rectangle(x, y, width, height);
    }

    /// <summary>
    /// Computes an initial preview window size whose inner viewport matches the desktop aspect ratio
    /// exactly, avoiding black side/top bars when the preview opens.
    /// </summary>
    public static Size ComputeInitialWindowSize(int desktopWidth, int desktopHeight, int topBarHeight, int borderThickness, Rectangle workingArea)
    {
        var aspect = (desktopWidth > 0 && desktopHeight > 0)
            ? (double)desktopWidth / desktopHeight
            : 16.0 / 9.0;

        var maxViewportW = Math.Max(480, (int)Math.Floor(workingArea.Width * 0.72) - borderThickness * 2);
        var maxViewportH = Math.Max(270, (int)Math.Floor(workingArea.Height * 0.72) - topBarHeight - borderThickness * 2);

        var targetW = Math.Min(desktopWidth > 0 ? desktopWidth : 1280, maxViewportW);
        var targetH = (int)Math.Round(targetW / aspect);
        if (targetH > maxViewportH)
        {
            targetH = maxViewportH;
            targetW = (int)Math.Round(targetH * aspect);
        }

        return new Size(
            Math.Max(480, targetW + borderThickness * 2),
            Math.Max(320, targetH + topBarHeight + borderThickness * 2));
    }

    /// <summary>
    /// Computes a compact always-on-top mini window (PiP) matching the desktop aspect ratio,
    /// anchored to the bottom-right corner of <paramref name="workingArea"/>.
    /// </summary>
    public static Rectangle ComputeMiniWindowBounds(
        int desktopWidth,
        int desktopHeight,
        int topBarHeight,
        int borderThickness,
        Rectangle workingArea,
        int targetViewportWidth = 420,
        int margin = 20)
    {
        var aspect = (desktopWidth > 0 && desktopHeight > 0)
            ? (double)desktopWidth / desktopHeight
            : 16.0 / 9.0;

        var maxW = Math.Max(240, workingArea.Width - margin * 2 - borderThickness * 2);
        var maxH = Math.Max(135, workingArea.Height - margin * 2 - topBarHeight - borderThickness * 2);

        var viewportW = Math.Clamp(targetViewportWidth, 240, maxW);
        var viewportH = (int)Math.Round(viewportW / aspect);
        if (viewportH > maxH)
        {
            viewportH = maxH;
            viewportW = Math.Max(240, (int)Math.Round(viewportH * aspect));
        }

        var winW = viewportW + borderThickness * 2;
        var winH = viewportH + topBarHeight + borderThickness * 2;
        var x = Math.Max(workingArea.Left, workingArea.Right - winW - margin);
        var y = Math.Max(workingArea.Top, workingArea.Bottom - winH - margin);
        return new Rectangle(x, y, winW, winH);
    }

    /// <summary>
    /// Computes the next (ReadOnly, GameMouse) state when one of the two preview input-mode toggles is clicked.
    /// Game mouse requires explicitly leaving read-only mode first.
    /// </summary>
    public static (bool ReadOnly, bool GameMouse) ResolveInputModeToggle(
        bool currentReadOnly,
        bool currentGameMouse,
        bool togglingReadOnly)
    {
        if (togglingReadOnly)
        {
            var nextReadOnly = !currentReadOnly;
            return (nextReadOnly, nextReadOnly ? false : currentGameMouse);
        }

        return (currentReadOnly, !currentReadOnly && !currentGameMouse);
    }

    /// <summary>
    /// True when the cursor is inside the top-center reveal strip of the fullscreen monitor.
    /// </summary>
    public static bool IsInFullScreenExitTriggerZone(Point cursor, Rectangle screenBounds, int overlayWidth, int triggerHeight = 48)
    {
        var halfWidth = Math.Max(overlayWidth / 2 + 120, screenBounds.Width / 6);
        var centerX = screenBounds.Left + screenBounds.Width / 2;
        return cursor.X >= centerX - halfWidth &&
               cursor.X <= centerX + halfWidth &&
               cursor.Y >= screenBounds.Top &&
               cursor.Y <= screenBounds.Top + triggerHeight;
    }

    /// <summary>
    /// Decides whether the YouTube-style top-center "Exit Full Screen" overlay should be visible.
    /// </summary>
    public static bool ShouldShowFullScreenExitOverlay(
        Point cursor,
        Rectangle screenBounds,
        Rectangle overlayBounds,
        bool currentlyVisible,
        bool isHostForeground,
        double elapsedSinceLeftMs,
        double hideDelayMs = 600,
        int triggerHeight = 48)
    {
        if (!isHostForeground)
            return false;

        if (IsInFullScreenExitTriggerZone(cursor, screenBounds, overlayBounds.Width, triggerHeight))
            return true;

        if (!currentlyVisible)
            return false;

        var keepVisibleZone = Rectangle.FromLTRB(
            overlayBounds.Left - 48,
            screenBounds.Top,
            overlayBounds.Right + 48,
            overlayBounds.Bottom + 28);
        if (keepVisibleZone.Contains(cursor))
            return true;

        return elapsedSinceLeftMs < hideDelayMs;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_form is { IsDisposed: false })
            {
                _form.BeginInvoke(() =>
                {
                    _isDisconnecting = true;
                    _form.ForceCloseAndExit();
                });
            }
        }
        catch
        {
            // Ignore shutdown races.
        }

        _formReady.Dispose();
    }

    [ComImport]
    [Guid("302D8188-0052-4807-806A-362B628F9AC5")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMsRdpExtendedSettings
    {
        void set_Property([In, MarshalAs(UnmanagedType.BStr)] string bstrPropertyName, [In] ref object pVariant);
        object get_Property([In, MarshalAs(UnmanagedType.BStr)] string bstrPropertyName);
    }

    [ComImport]
    [Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IMsTscAxEvents
    {
        [DispId(1)] void OnConnecting();
        [DispId(2)] void OnConnected();
        [DispId(3)] void OnLoginComplete();
        [DispId(4)] void OnDisconnected(int discReason);
        [DispId(5)] void OnEnterFullScreenMode();
        [DispId(6)] void OnLeaveFullScreenMode();
        [DispId(8)] void OnRequestGoFullScreen();
        [DispId(9)] void OnRequestLeaveFullScreen();
        [DispId(10)] void OnFatalError(int errorCode);
        [DispId(14)] void OnRequestContainerMinimize();
        [DispId(18)] void OnAuthenticationWarningDisplayed();
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class RdpEventSink : IMsTscAxEvents
    {
        private readonly Action _onConnecting;
        private readonly Action _onConnected;
        private readonly Action _onLoginComplete;
        private readonly Action<int> _onDisconnected;
        private readonly Action _onEnterFullScreenMode;
        private readonly Action _onLeaveFullScreenMode;
        private readonly Action _onRequestGoFullScreen;
        private readonly Action _onRequestLeaveFullScreen;
        private readonly Action<int> _onFatalError;
        private readonly Action _onRequestContainerMinimize;
        private readonly Action _onAuthWarning;

        public RdpEventSink(
            Action onConnecting,
            Action onConnected,
            Action onLoginComplete,
            Action<int> onDisconnected,
            Action onEnterFullScreenMode,
            Action onLeaveFullScreenMode,
            Action onRequestGoFullScreen,
            Action onRequestLeaveFullScreen,
            Action<int> onFatalError,
            Action onRequestContainerMinimize,
            Action onAuthWarning)
        {
            _onConnecting = onConnecting;
            _onConnected = onConnected;
            _onLoginComplete = onLoginComplete;
            _onDisconnected = onDisconnected;
            _onEnterFullScreenMode = onEnterFullScreenMode;
            _onLeaveFullScreenMode = onLeaveFullScreenMode;
            _onRequestGoFullScreen = onRequestGoFullScreen;
            _onRequestLeaveFullScreen = onRequestLeaveFullScreen;
            _onFatalError = onFatalError;
            _onRequestContainerMinimize = onRequestContainerMinimize;
            _onAuthWarning = onAuthWarning;
        }

        public void OnConnecting() => _onConnecting();
        public void OnConnected() => _onConnected();
        public void OnLoginComplete() => _onLoginComplete();
        public void OnDisconnected(int discReason) => _onDisconnected(discReason);
        public void OnEnterFullScreenMode() => _onEnterFullScreenMode();
        public void OnLeaveFullScreenMode() => _onLeaveFullScreenMode();
        public void OnRequestGoFullScreen() => _onRequestGoFullScreen();
        public void OnRequestLeaveFullScreen() => _onRequestLeaveFullScreen();
        public void OnFatalError(int errorCode) => _onFatalError(errorCode);
        public void OnRequestContainerMinimize() => _onRequestContainerMinimize();
        public void OnAuthenticationWarningDisplayed() => _onAuthWarning();
    }

    private sealed class RdpAxHost : AxHost
    {
        private IConnectionPoint? _connectionPoint;
        private int _cookie;

        public RdpAxHost(string clsid) : base(clsid)
        {
        }

        public object Ocx => GetOcx() ?? throw new InvalidOperationException("RDP ActiveX control is not initialized.");

        public object? TryGetOcx() => IsHandleCreated ? GetOcx() : null;

        public void AttachEvents(RdpEventSink sink)
        {
            DetachEvents();
            if (GetOcx() is IConnectionPointContainer cpc)
            {
                var eventsGuid = typeof(IMsTscAxEvents).GUID;
                cpc.FindConnectionPoint(ref eventsGuid, out _connectionPoint);
                _connectionPoint?.Advise(sink, out _cookie);
            }
        }

        public void DetachEvents()
        {
            if (_connectionPoint is not null && _cookie != 0)
            {
                try { _connectionPoint.Unadvise(_cookie); } catch { }
                _cookie = 0;
                _connectionPoint = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            DetachEvents();
            base.Dispose(disposing);
        }
    }

    private static Font CreateUiFont(float sizePt, FontStyle style = FontStyle.Regular)
    {
        // Segoe UI has no CJK glyphs; Windows GDI FontLink maps Simplified Chinese across multiple
        // fallback fonts (Meiryo UI, MS UI Gothic, JhengHei UI, YaHei UI) with mismatched weights.
        // Pick the native UI font for the active language so all glyphs render with uniform weight.
        string[] candidates = Loc.CurrentLanguage switch
        {
            AppLanguage.ZhHans => ["Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI"],
            AppLanguage.ZhHant => ["Microsoft JhengHei UI", "Microsoft JhengHei", "Segoe UI"],
            _ => ["Segoe UI"]
        };
        foreach (var name in candidates)
        {
            var font = new Font(name, sizePt, style);
            if (string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase))
                return font;
            font.Dispose();
        }
        return new Font("Segoe UI", sizePt, style);
    }

    private sealed class FullScreenExitOverlayForm : Form
    {
        private string _labelText = string.Empty;
        private bool _isHovered;
        private bool _isPressed;
        private Font _labelFont;

        public event Action? ExitFullScreenRequested;

        public FullScreenExitOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(28, 28, 30);
            Opacity = 0.94;
            Cursor = Cursors.Hand;
            _labelFont = CreateUiFont(10f);

            MouseEnter += (_, _) => { _isHovered = true; Invalidate(); };
            MouseLeave += (_, _) => { _isHovered = false; _isPressed = false; Invalidate(); };
            MouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    _isPressed = true;
                    Invalidate();
                }
            };
            MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    var clicked = _isPressed && ClientRectangle.Contains(e.Location);
                    _isPressed = false;
                    Invalidate();
                    if (clicked)
                    {
                        ExitFullScreenRequested?.Invoke();
                    }
                }
            };

            UpdateLocalization();
        }

        protected override bool ShowWithoutActivation => true;

        private int ScalePx(int px96) => (int)Math.Round(px96 * (DeviceDpi / 96f));

        public void UpdateLocalization()
        {
            var oldFont = _labelFont;
            _labelFont = CreateUiFont(10f);
            oldFont.Dispose();
            _labelText = Loc.Get("Child_PreviewExitFullScreen");
            UpdateLayoutForDpi();
        }

        public void UpdateLayoutForDpi()
        {
            var textSize = TextRenderer.MeasureText(
                _labelText,
                _labelFont,
                Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            var iconSize = ScalePx(14);
            var iconGap = ScalePx(10);
            var horizPad = ScalePx(22);
            var targetWidth = Math.Clamp(horizPad * 2 + iconSize + iconGap + textSize.Width, ScalePx(168), ScalePx(360));
            var targetHeight = Math.Max(ScalePx(44), textSize.Height + ScalePx(20));

            if (Width != targetWidth || Height != targetHeight)
            {
                Size = new Size(targetWidth, targetHeight);
                ApplyPillRegion();
            }
            Invalidate();
        }

        public void PositionAtTopCenter(Rectangle screenBounds)
        {
            var x = screenBounds.Left + (screenBounds.Width - Width) / 2;
            var y = screenBounds.Top + ScalePx(14);
            Location = new Point(x, y);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            UpdateLayoutForDpi();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var fillColor = _isPressed
                ? Color.FromArgb(68, 68, 74)
                : _isHovered
                    ? Color.FromArgb(50, 50, 56)
                    : Color.FromArgb(28, 28, 30);
            var borderColor = _isHovered
                ? Color.FromArgb(128, 128, 138)
                : Color.FromArgb(84, 84, 92);

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            var radius = Math.Max(1, rect.Height / 2);
            using var path = CreateRoundedRectPath(rect, radius);
            using var fillBrush = new SolidBrush(fillColor);
            using var borderPen = new Pen(borderColor, Math.Max(1f, DeviceDpi / 96f));
            g.FillPath(fillBrush, path);
            g.DrawPath(borderPen, path);

            // Draw a crisp geometric close/exit icon + centered label.
            var textSize = TextRenderer.MeasureText(
                _labelText,
                _labelFont,
                Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            var iconSize = ScalePx(12);
            var gap = ScalePx(10);
            var totalContentWidth = iconSize + gap + textSize.Width;
            var startX = (Width - totalContentWidth) / 2;
            var iconTop = (Height - iconSize) / 2;

            using var iconPen = new Pen(Color.FromArgb(240, 240, 245), Math.Max(1.6f, 1.6f * (DeviceDpi / 96f)))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(iconPen, startX, iconTop, startX + iconSize, iconTop + iconSize);
            g.DrawLine(iconPen, startX + iconSize, iconTop, startX, iconTop + iconSize);

            var textRect = new Rectangle(
                startX + iconSize + gap,
                (Height - textSize.Height) / 2,
                textSize.Width + ScalePx(4),
                textSize.Height);
            TextRenderer.DrawText(
                g,
                _labelText,
                _labelFont,
                textRect,
                Color.White,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        private void ApplyPillRegion()
        {
            var radius = Math.Max(1, Height / 2);
            using var path = CreateRoundedRectPath(new Rectangle(0, 0, Width, Height), radius);
            var old = Region;
            Region = new Region(path);
            old?.Dispose();
        }

        private static GraphicsPath CreateRoundedRectPath(Rectangle bounds, int radius)
        {
            var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _labelFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private enum CaptionIconKind
    {
        Minimize,
        Maximize,
        Restore,
        Close
    }

    /// <summary>A label drawn on one line that ends in "…" when it does not fit (Label's AutoEllipsis wraps first).</summary>
    private sealed class EllipsisLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            var bounds = new Rectangle(
                Padding.Left, Padding.Top,
                Math.Max(0, ClientSize.Width - Padding.Horizontal), Math.Max(0, ClientSize.Height - Padding.Vertical));
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    private static readonly Color BarMutedForeground = Color.FromArgb(160, 160, 170);

    private sealed class NoFocusButton : Button
    {
        public NoFocusButton()
        {
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override bool ShowFocusCues => false;

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled)
            {
                base.OnPaint(e);
                return;
            }

            // WinForms ignores ForeColor for disabled flat buttons and darkens the already dark
            // preview background to draw their text. Keep real disabled semantics in read-only mode.
            e.Graphics.Clear(BackColor);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, FlatAppearance.BorderColor, ButtonBorderStyle.Solid);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, BarMutedForeground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    private sealed class CaptionButton : Control
    {
        private readonly Color _hoverColor;
        private readonly Color _downColor;
        private CaptionIconKind _iconKind;
        private bool _hovered;
        private bool _pressed;

        public CaptionButton(CaptionIconKind iconKind, string accessibleName, Color hoverColor, Color downColor)
        {
            _iconKind = iconKind;
            _hoverColor = hoverColor;
            _downColor = downColor;
            AccessibleName = accessibleName;
            AccessibleRole = AccessibleRole.PushButton;
            Dock = DockStyle.Right;
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.FromArgb(24, 24, 27);
            Cursor = Cursors.Hand;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public CaptionIconKind IconKind
        {
            get => _iconKind;
            set
            {
                if (_iconKind == value) return;
                _iconKind = value;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            _pressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                _pressed = false;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var bg = _pressed
                ? _downColor
                : _hovered
                    ? _hoverColor
                    : (Parent?.BackColor ?? Color.FromArgb(24, 24, 27));
            using (var bgBrush = new SolidBrush(bg))
            {
                g.FillRectangle(bgBrush, ClientRectangle);
            }

            var scale = DeviceDpi / 96f;
            var size = Math.Max(10, (int)Math.Round(10 * scale));
            var stroke = Math.Max(1f, 1.15f * scale);
            var cx = Width / 2;
            var cy = Height / 2;
            var left = cx - size / 2;
            var top = cy - size / 2;

            using var pen = new Pen(Color.FromArgb(232, 232, 238), stroke);
            switch (_iconKind)
            {
                case CaptionIconKind.Minimize:
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawLine(pen, left, cy, left + size, cy);
                    break;

                case CaptionIconKind.Maximize:
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawRectangle(pen, left, top, size, size);
                    break;

                case CaptionIconKind.Restore:
                {
                    g.SmoothingMode = SmoothingMode.None;
                    var offset = Math.Max(2, (int)Math.Round(2 * scale));
                    var box = size - offset;
                    // Back square (top-right)
                    g.DrawLine(pen, left + offset, top, left + size, top);
                    g.DrawLine(pen, left + size, top, left + size, top + box);
                    // Front square (bottom-left)
                    g.DrawRectangle(pen, left, top + offset, box, box);
                    break;
                }

                case CaptionIconKind.Close:
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, left, top, left + size, top + size);
                    g.DrawLine(pen, left + size, top, left, top + size);
                    break;
            }
        }
    }

    // Both direct and normal previews use the same RDP input window.
    internal sealed class PreviewInput
    {
        public bool ReadOnly { get; private set; } = true;
        public bool GameMouse { get; private set; }
        public bool Visible { get; private set; }
        public bool AllowInput => Visible && !ReadOnly;

        public void SetVisible(bool visible)
        {
            Visible = visible;
            if (!visible) (ReadOnly, GameMouse) = (true, false);
        }

        public void Toggle(bool readOnly)
        {
            if (Visible)
                (ReadOnly, GameMouse) = ResolveInputModeToggle(ReadOnly, GameMouse, readOnly);
        }
    }

    private sealed class RdpHostForm : Form
    {
        private readonly string _clsid;
        private readonly Panel _topBar;
        private readonly Panel _iconBox;
        private readonly Image? _iconImage;
        private readonly Label _titleLabel;
        private readonly Label _resolutionLabel;
        private readonly Panel _fullScreenHost;
        private readonly Button _fullScreenButton;
        private readonly Panel _switcherHost;
        private readonly Button _switcherButton;
        private readonly Panel _startHost;
        private readonly Button _startButton;
        private readonly Panel _gameMouseHost;
        private readonly Button _gameMouseButton;
        private readonly GameMouseCapture _gameMouse = new();
        private readonly Panel _readOnlyHost;
        private readonly Button _readOnlyButton;
        private readonly Panel _muteHost;
        private readonly Button _muteButton;
        private readonly Panel _pinHost;
        private readonly Button _pinButton;
        private readonly Panel _miniHost;
        private readonly Button _miniButton;
        private readonly DirectViewSurface _directView = new();
        private readonly System.Windows.Forms.Timer _viewportSettleTimer;
        private bool _isTopMost;
        private bool _isMiniMode;
        private bool _savedTopMostBeforeMini;
        private Point _savedNormalLocationBeforeMini;
        private Size _savedNormalSizeBeforeMini;
        private FormWindowState _savedNormalStateBeforeMini = FormWindowState.Normal;
        private bool _directViewEnabled;
        private int _directViewCounter;
        private bool _fpsEnabled;
        private bool _directViewPreferred = true;
        private bool _fpsPreferred;
        private double? _sessionFps;
        private string _resolutionText = string.Empty;
        private string? _gpuText;
        private string? _gameGpuText;
        private readonly ProcessAudioMuter _audioMuter = new(muted: true);
        private bool _audioMuted = true;
        private readonly System.Windows.Forms.Timer _gameMouseTimer;
        private readonly PreviewInput _input = new();
        private bool _altReleased;
        private bool _gameMouseAgentReady;
        private bool _sessionCursorVisible;
        private readonly ToolTip _barToolTip = new();
        private Font _barToolTipFont;
        private readonly CaptionButton _minimizeButton;
        private readonly CaptionButton _maximizeButton;
        private readonly CaptionButton _closeButton;
        private readonly Panel _viewportHost;
        private readonly FullScreenExitOverlayForm _exitOverlay;
        private readonly System.Windows.Forms.Timer _fullScreenHoverTimer;
        private RdpAxHost _axHost;
        private readonly RdpEventSink _eventSink;
        private RdpLoopbackCredential? _activeCredential;
        private bool _allowClose;
        private bool _isFullScreen;
        private int _desktopWidth = 1920;
        private int _desktopHeight = 1080;
        private bool? _lastSmartSizing;
        private uint _lastAppliedZoomLevel = 100u;
        private FormWindowState _savedWindowState = FormWindowState.Normal;
        private Rectangle _fullScreenBounds;
        private DateTime _lastOverlayHoverUtc = DateTime.MinValue;
        private bool _hasUserSizedWindow;
        private Point _lastVisibleLocation = new(80, 80);
        private Size _lastVisibleSize = new(1280, 760);

        public event Action<string>? DiagnosticLog;
        public event Action? RdpConnected;
        public event Action? RdpLoginComplete;
        public event Action<int, int, string>? RdpDisconnected;
        public event Action<int>? RdpFatalError;
        public event Action? UserHidPreview;

        /// <summary>A title-bar shortcut button was clicked (see <see cref="ChildSessionShortcuts"/>).</summary>
        public event Action<string>? ShortcutRequested;

        /// <summary>Relative mouse movement read in game mouse mode, for the agent to replay in the session.</summary>
        public event Action<int, int>? GameMouseMoved;

        /// <summary>Direct view was turned on (the shared frame buffer's name) or off (null).</summary>
        public event Action<string?>? DirectViewStreamChanged;

        /// <summary>The FPS display was turned on or off.</summary>
        public event Action<bool>? FpsDisplayChanged;

        /// <summary>The user switched direct view or the FPS display: (direct view, FPS display) to save.</summary>

        /// <summary>The saved choices, applied now when the agent is ready and otherwise once it is.</summary>
        public void SetPreferredToggles(bool directView, bool fpsDisplay)
        {
            _directViewPreferred = directView;
            _fpsPreferred = fpsDisplay;
            if (!_gameMouseAgentReady) return;
            SetDirectView(directView);
            SetFpsDisplay(fpsDisplay);
        }

        public void ShowSessionGpu(string name)
        {
            _gpuText = name;
            UpdateResolutionLabel();
        }

        public void SetSessionCursorVisible(bool visible) => _sessionCursorVisible = visible;

        public void ShowGameGpu(string? name)
        {
            _gameGpuText = name;
            UpdateResolutionLabel();
        }

        public void ShowSessionFps(double fps)
        {
            if (!_fpsEnabled) return;
            _sessionFps = fps;
            UpdateResolutionLabel();
        }

        /// <summary>Whether an agent is connected to replay game mouse movement and stream direct view.</summary>
        public void SetGameMouseAgentReady(bool ready)
        {
            _gameMouseAgentReady = ready;
            // The stream ended with the agent; show the Remote Desktop picture again.
            if (!ready && _directViewEnabled)
                SetDirectView(false);
            if (!ready && _fpsEnabled)
                SetFpsDisplay(false);
            // The saved choices come back with the agent.
            if (ready)
            {
                if (_directViewPreferred) SetDirectView(true);
                if (_fpsPreferred) SetFpsDisplay(true);
            }
        }

        public RdpHostForm(string clsid)
        {
            _clsid = clsid;
            AutoScaleMode = AutoScaleMode.Dpi;
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.None;
            Text = Loc.Get("Child_PreviewWindowTitle");
            BackColor = Color.FromArgb(58, 58, 64); // 1px subtle border via Padding in normal mode
            Padding = new Padding(1);
            MinimumSize = new Size(480, 320);
            StartPosition = FormStartPosition.Manual;
            Size = _lastVisibleSize;
            Location = new Point(-32000, -32000);
            ShowInTaskbar = false;
            Opacity = 0;

            try
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                {
                    Icon = Icon.ExtractAssociatedIcon(exePath);
                    _iconImage = Icon?.ToBitmap();
                }
            }
            catch
            {
                // Keep default icon if extraction fails.
            }

            _topBar = new Panel
            {
                Dock = DockStyle.Top,
                BackColor = Color.FromArgb(24, 24, 27)
            };
            _topBar.MouseDown += OnTitleBarMouseDown;
            _topBar.DoubleClick += (_, _) => ToggleMaximize();
            _topBar.Resize += (_, _) => UpdateBarCompactness();

            _iconBox = new Panel
            {
                Dock = DockStyle.Left,
                BackColor = Color.Transparent
            };
            _iconBox.Paint += (_, e) =>
            {
                if (_iconImage is null) return;
                var size = ScalePx(16);
                var x = ScalePx(12);
                var y = (_iconBox.Height - size) / 2;
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(_iconImage, new Rectangle(x, y, size, size));
            };
            _iconBox.MouseDown += OnTitleBarMouseDown;
            _iconBox.DoubleClick += (_, _) => ToggleMaximize();

            _barToolTipFont = CreateUiFont(9f);
            _barToolTip.OwnerDraw = true;
            _barToolTip.Popup += OnBarToolTipPopup;
            _barToolTip.Draw += OnBarToolTipDraw;

            _titleLabel = new Label
            {
                Dock = DockStyle.Left,
                AutoSize = false,
                ForeColor = Color.FromArgb(236, 236, 240),
                Font = CreateUiFont(9.5f),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent,
                Text = Loc.Get("Child_PreviewTitleShort")
            };
            _titleLabel.MouseDown += OnTitleBarMouseDown;
            _titleLabel.DoubleClick += (_, _) => ToggleMaximize();

            // Takes the space the buttons leave and ends in "…" when that is not enough, rather than running under
            // them; the full text is in its tooltip.
            _resolutionLabel = new EllipsisLabel
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                ForeColor = Color.FromArgb(148, 148, 158),
                Font = CreateUiFont(8.5f),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent,
                Text = string.Empty
            };
            _resolutionLabel.MouseDown += OnTitleBarMouseDown;
            _resolutionLabel.DoubleClick += (_, _) => ToggleMaximize();

            _closeButton = new CaptionButton(CaptionIconKind.Close, "Close", Color.FromArgb(196, 43, 28), Color.FromArgb(170, 34, 22));
            _closeButton.Click += (_, _) =>
            {
                SetPreviewVisible(false);
                UserHidPreview?.Invoke();
            };

            _maximizeButton = new CaptionButton(CaptionIconKind.Maximize, "Maximize", Color.FromArgb(48, 48, 54), Color.FromArgb(64, 64, 72));
            _maximizeButton.Click += (_, _) => ToggleMaximize();

            _minimizeButton = new CaptionButton(CaptionIconKind.Minimize, "Minimize", Color.FromArgb(48, 48, 54), Color.FromArgb(64, 64, 72));
            _minimizeButton.Click += (_, _) =>
            {
                SetPreviewVisible(false);
                UserHidPreview?.Invoke();
            };

            _fullScreenHost = new Panel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            _fullScreenButton = new NoFocusButton
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(42, 42, 48),
                ForeColor = Color.FromArgb(240, 240, 245),
                Font = CreateUiFont(9f),
                TextAlign = ContentAlignment.MiddleCenter,
                UseCompatibleTextRendering = false,
                Cursor = Cursors.Hand,
                TabStop = false
            };
            _fullScreenButton.FlatAppearance.BorderColor = Color.FromArgb(68, 68, 76);
            _fullScreenButton.FlatAppearance.BorderSize = 1;
            _fullScreenButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(62, 62, 70);
            _fullScreenButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(78, 78, 88);
            _fullScreenButton.Click += (_, _) => EnterFullScreen();
            _fullScreenHost.Controls.Add(_fullScreenButton);

            // Alt+Tab and the Windows key stay on the main desktop, so these press them inside the Child Session.
            (_switcherHost, _switcherButton) = CreateBarButton(() => RequestShortcut(ChildSessionShortcuts.WindowSwitcher));
            (_startHost, _startButton) = CreateBarButton(() => RequestShortcut(ChildSessionShortcuts.Start));
            (_gameMouseHost, _gameMouseButton) = CreateBarButton(ToggleGameMouse);
            (_readOnlyHost, _readOnlyButton) = CreateBarButton(ToggleReadOnly);
            (_muteHost, _muteButton) = CreateBarButton(ToggleAudioMuted);
            _muteButton.Font = new Font("Segoe MDL2 Assets", 11f, FontStyle.Regular);
            (_pinHost, _pinButton) = CreateBarButton(ToggleTopMost);
            _pinButton.Font = new Font("Segoe MDL2 Assets", 10.5f, FontStyle.Regular);
            (_miniHost, _miniButton) = CreateBarButton(ToggleMiniMode);
            _miniButton.Font = new Font("Segoe MDL2 Assets", 10.5f, FontStyle.Regular);

            // WinForms DockStyle.Left/Right order: controls added LAST dock closest to the outer edge.
            _topBar.Controls.Add(_resolutionLabel);
            _topBar.Controls.Add(_titleLabel);
            _topBar.Controls.Add(_iconBox);
            _topBar.Controls.Add(_muteHost);
            _topBar.Controls.Add(_readOnlyHost);
            _topBar.Controls.Add(_gameMouseHost);
            _topBar.Controls.Add(_startHost);
            _topBar.Controls.Add(_switcherHost);
            _topBar.Controls.Add(_pinHost);
            _topBar.Controls.Add(_miniHost);
            _topBar.Controls.Add(_fullScreenHost);
            _topBar.Controls.Add(_minimizeButton);
            _topBar.Controls.Add(_maximizeButton);
            _topBar.Controls.Add(_closeButton);
            ApplyTopBarDpiLayout();

            _viewportSettleTimer = new System.Windows.Forms.Timer { Interval = 60 };
            _viewportSettleTimer.Tick += (_, _) =>
            {
                _viewportSettleTimer.Stop();
                if (IsDisposed || _axHost is null || _axHost.IsDisposed) return;
                if (_directView.IsAttachedInside)
                    _directView.Reposition(_axHost.ClientSize);
            };

            _viewportHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.Black
            };
            _viewportHost.SizeChanged += (_, _) => LayoutViewport();

            // Add Fill container before Top bar so WinForms docks _topBar first and _viewportHost fills the rest.
            Controls.Add(_viewportHost);
            Controls.Add(_topBar);

            _axHost = CreateAxHost();
            _directView.DiagnosticLog += message => DiagnosticLog?.Invoke(message);
            _viewportHost.Controls.Add(_directView);
            _directView.BringToFront();
            LayoutViewport();

            _exitOverlay = new FullScreenExitOverlayForm();
            _exitOverlay.ExitFullScreenRequested += ExitFullScreen;

            _fullScreenHoverTimer = new System.Windows.Forms.Timer { Interval = 60 };
            _fullScreenHoverTimer.Tick += (_, _) => UpdateFullScreenExitOverlay();

            _gameMouse.MouseMoved += (dx, dy) => GameMouseMoved?.Invoke(dx, dy);
            _gameMouse.DiagnosticLog += message => DiagnosticLog?.Invoke(message);
            _gameMouseTimer = new System.Windows.Forms.Timer { Interval = 10 };
            _gameMouseTimer.Tick += (_, _) => UpdateGameMouseCapture();

            UpdatePreviewLocalization();
            Loc.LanguageChanged += OnLanguageChanged;

            _eventSink = new RdpEventSink(
                () => DiagnosticLog?.Invoke("RDP 事件: OnConnecting"),
                () =>
                {
                    if (_activeCredential is { SaveOnSuccess: true } toSave)
                    {
                        _activeCredential = null;
                        if (TryWriteGenericCredential(ManagedLoopbackCredentialTarget, toSave.UserName, toSave.Password))
                        {
                            TryDeleteFallbackLoopbackCredential();
                            DiagnosticLog?.Invoke($"已将本地子会话凭据保存到 Windows 凭据管理器（{ManagedLoopbackCredentialTarget}）。");
                        }
                        else
                        {
                            var err = Marshal.GetLastWin32Error();
                            if (TryWriteFallbackLoopbackCredential(toSave.UserName, toSave.Password))
                            {
                                DiagnosticLog?.Invoke($"保存本地子会话凭据到 Windows 凭据管理器失败 (错误码 {err})，已回退到本地加密文件保存。");
                            }
                            else
                            {
                                DiagnosticLog?.Invoke($"保存本地子会话凭据失败 (错误码 {err})。");
                            }
                        }
                    }
                    else
                    {
                        _activeCredential = null;
                    }
                    if (!IsDisposed)
                    {
                        BeginInvoke(() =>
                        {
                            LayoutViewport();
                            ApplyReadOnlyState();
                        });
                    }
                    RdpConnected?.Invoke();
                },
                () =>
                {
                    if (!IsDisposed)
                    {
                        BeginInvoke(() =>
                        {
                            LayoutViewport();
                            ApplyReadOnlyState();
                        });
                    }
                    RdpLoginComplete?.Invoke();
                    // Direct view stayed on across a reconnect: back inside the new connection's windows.
                    if (_directViewEnabled) _directView.AttachInside(_axHost);
                },
                reason =>
                {
                    _activeCredential = null;
                    if (!IsDisposed)
                    {
                        BeginInvoke(ExitFullScreen);
                    }
                    int extReason = 0;
                    string desc = string.Empty;
                    try
                    {
                        dynamic rdp = _axHost.Ocx;
                        extReason = (int)rdp.ExtendedDisconnectReason;
                        desc = (string)rdp.GetErrorDescription((uint)reason, (uint)extReason);
                    }
                    catch { }
                    _directView.Detach(_viewportHost);
                    RdpDisconnected?.Invoke(reason, extReason, desc);
                },
                () => DiagnosticLog?.Invoke("RDP 事件: OnEnterFullScreenMode"),
                () =>
                {
                    DiagnosticLog?.Invoke("RDP 事件: OnLeaveFullScreenMode");
                    if (!IsDisposed)
                    {
                        BeginInvoke(() =>
                        {
                            if (!IsDisposed && _isFullScreen)
                            {
                                ExitFullScreen();
                            }
                        });
                    }
                },
                () =>
                {
                    DiagnosticLog?.Invoke("RDP 事件: OnRequestGoFullScreen");
                    if (!IsDisposed)
                    {
                        BeginInvoke(() =>
                        {
                            if (!IsDisposed && _input.Visible)
                            {
                                EnterFullScreen();
                            }
                        });
                    }
                },
                () =>
                {
                    DiagnosticLog?.Invoke("RDP 事件: OnRequestLeaveFullScreen");
                    if (!IsDisposed)
                    {
                        BeginInvoke(() =>
                        {
                            if (!IsDisposed)
                            {
                                ExitFullScreen();
                            }
                        });
                    }
                },
                code =>
                {
                    _activeCredential = null;
                    if (!IsDisposed)
                    {
                        BeginInvoke(ExitFullScreen);
                    }
                    RdpFatalError?.Invoke(code);
                },
                () =>
                {
                    DiagnosticLog?.Invoke("RDP 事件: OnRequestContainerMinimize");
                    if (!IsDisposed)
                    {
                        BeginInvoke(() =>
                        {
                            if (IsDisposed)
                                return;

                            SetPreviewVisible(false);
                            UserHidPreview?.Invoke();
                        });
                    }
                },
                () =>
                {
                    // If our managed saved credential was rejected, remove the stale entry so
                    // the next connection prompts for a fresh password.
                    if (_activeCredential?.LoadedFromTarget == ManagedLoopbackCredentialTarget)
                    {
                        if (TryDeleteGenericCredential(ManagedLoopbackCredentialTarget))
                        {
                            DiagnosticLog?.Invoke($"已清除失效的本地子会话凭据（{ManagedLoopbackCredentialTarget}）。");
                        }
                    }
                    else if (_activeCredential?.LoadedFromTarget == FallbackLoopbackCredentialTarget)
                    {
                        if (TryDeleteFallbackLoopbackCredential())
                        {
                            DiagnosticLog?.Invoke("已清除失效的本地加密子会话凭据。");
                        }
                    }
                    _activeCredential = null;
                    DiagnosticLog?.Invoke("RDP 事件: OnAuthenticationWarningDisplayed");
                });

            FormClosing += (_, e) =>
            {
                if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    SetPreviewVisible(false);
                    UserHidPreview?.Invoke();
                }
            };
        }

        private void OnLanguageChanged(AppLanguage _)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(UpdatePreviewLocalization);
            }
            catch
            {
                // Ignore races during shutdown.
            }
        }

        private void OnTitleBarMouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _isFullScreen)
                return;
            if (e.Clicks == 2)
                return;

            const int WM_NCLBUTTONDOWN = 0x00A1;
            const int HTCAPTION = 2;
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        private void ToggleMaximize()
        {
            if (_isFullScreen) return;
            if (WindowState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
            }
            else
            {
                var wa = Screen.FromControl(this).WorkingArea;
                MaximizedBounds = new Rectangle(wa.Left - Screen.FromControl(this).Bounds.Left, wa.Top - Screen.FromControl(this).Bounds.Top, wa.Width, wa.Height);
                WindowState = FormWindowState.Maximized;
            }
            UpdateWindowChromeState();
            BeginInvoke(() => LayoutViewport());
        }

        private void UpdateWindowChromeState()
        {
            var isNormal = !_isFullScreen && WindowState == FormWindowState.Normal;
            Padding = isNormal ? new Padding(1) : Padding.Empty;
            BackColor = isNormal ? Color.FromArgb(58, 58, 64) : Color.Black;
            if (_maximizeButton is not null)
            {
                _maximizeButton.IconKind = WindowState == FormWindowState.Maximized
                    ? CaptionIconKind.Restore
                    : CaptionIconKind.Maximize;
            }
            if (IsHandleCreated)
            {
                ApplyWindowCornerPreference(Handle, rounded: isNormal);
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_GETMINMAXINFO = 0x0024;
            const int WM_NCHITTEST = 0x0084;
            const int HTLEFT = 10;
            const int HTRIGHT = 11;
            const int HTTOP = 12;
            const int HTTOPLEFT = 13;
            const int HTTOPRIGHT = 14;
            const int HTBOTTOM = 15;
            const int HTBOTTOMLEFT = 16;
            const int HTBOTTOMRIGHT = 17;

            if (m.Msg == WM_GETMINMAXINFO && !_isFullScreen && IsHandleCreated)
            {
                base.WndProc(ref m);
                var screen = Screen.FromHandle(Handle);
                var wa = screen.WorkingArea;
                var mb = screen.Bounds;
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(m.LParam);
                mmi.ptMaxPosition = new POINT { X = wa.Left - mb.Left, Y = wa.Top - mb.Top };
                mmi.ptMaxSize = new POINT { X = wa.Width, Y = wa.Height };
                // Portrait secondary monitors can be taller than the primary monitor; expand ptMaxTrackSize
                // so Windows does not clamp the window height to the primary monitor's height.
                mmi.ptMaxTrackSize = new POINT
                {
                    X = Math.Max(mmi.ptMaxTrackSize.X, mb.Width + 24),
                    Y = Math.Max(mmi.ptMaxTrackSize.Y, mb.Height + 24)
                };
                Marshal.StructureToPtr(mmi, m.LParam, true);
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == WM_NCHITTEST && !_isFullScreen && WindowState == FormWindowState.Normal)
            {
                base.WndProc(ref m);
                var lp = m.LParam.ToInt32();
                var pt = PointToClient(new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF))));
                var grip = Math.Max(6, ScalePx(6));
                var left = pt.X <= grip;
                var right = pt.X >= ClientSize.Width - grip;
                var top = pt.Y <= grip;
                var bottom = pt.Y >= ClientSize.Height - grip;

                if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
                if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
                if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
                if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
                if (left) { m.Result = (IntPtr)HTLEFT; return; }
                if (right) { m.Result = (IntPtr)HTRIGHT; return; }
                if (top) { m.Result = (IntPtr)HTTOP; return; }
                if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateWindowChromeState();
            LayoutViewport();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateWindowChromeState();
            ApplyTopBarDpiLayout();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            _lastSmartSizing = null;
            ApplyTopBarDpiLayout();
            LayoutViewport();
        }

        private int ScalePx(int px96) => (int)Math.Round(px96 * (DeviceDpi / 96f));

        private void ApplyTopBarDpiLayout()
        {
            var barHeight = _isMiniMode ? ScalePx(28) : ScalePx(38);
            var captionWidth = _isMiniMode ? ScalePx(34) : ScalePx(44);
            var textHeight = TextRenderer.MeasureText(
                string.IsNullOrEmpty(_fullScreenButton.Text) ? "Full Screen" : _fullScreenButton.Text,
                _fullScreenButton.Font).Height;
            if (!_isMiniMode)
                barHeight = Math.Max(barHeight, textHeight + ScalePx(16));

            _topBar.Height = barHeight;
            _topBar.Padding = new Padding(0);

            _iconBox.Width = ScalePx(12) + ScalePx(16) + ScalePx(8);
            _iconBox.Invalidate();

            var titleWidth = TextRenderer.MeasureText(_titleLabel.Text, _titleLabel.Font).Width + ScalePx(12);
            _titleLabel.Width = titleWidth;
            _titleLabel.Padding = new Padding(0, 0, ScalePx(8), 0);

            _resolutionLabel.Padding = new Padding(0, 0, ScalePx(8), 0);

            _closeButton.Width = captionWidth;
            _maximizeButton.Width = captionWidth;
            _minimizeButton.Width = captionWidth;

            var fsPadX = ScalePx(12);
            var fsPadY = _isMiniMode ? ScalePx(3) : ScalePx(5);
            _fullScreenHost.Padding = new Padding(0, fsPadY, ScalePx(8), fsPadY);
            _fullScreenButton.Padding = new Padding(fsPadX, 0, fsPadX, 0);
            _barButtonHeight = Math.Max(ScalePx(20), barHeight - fsPadY * 2);
            _fullScreenButton.MinimumSize = new Size(0, _barButtonHeight);
            foreach (var (barHost, barButton) in new[] { (_switcherHost, _switcherButton), (_startHost, _startButton), (_gameMouseHost, _gameMouseButton), (_readOnlyHost, _readOnlyButton), (_muteHost, _muteButton), (_pinHost, _pinButton), (_miniHost, _miniButton) })
            {
                barHost.Padding = new Padding(0, fsPadY, _isMiniMode ? ScalePx(4) : ScalePx(8), fsPadY);
                barButton.Padding = new Padding(fsPadX, 0, fsPadX, 0);
                barButton.MinimumSize = new Size(0, _barButtonHeight);
            }
            if (_input.ReadOnly)
            {
                var readOnlyPadX = _isMiniMode ? ScalePx(8) : fsPadX;
                _readOnlyButton.MinimumSize = new Size(0, _barButtonHeight);
                _readOnlyButton.MaximumSize = Size.Empty;
                _readOnlyButton.Padding = new Padding(readOnlyPadX, 0, readOnlyPadX, 0);
            }
            else
            {
                _readOnlyButton.MinimumSize = new Size(_barButtonHeight, _barButtonHeight);
                _readOnlyButton.MaximumSize = new Size(_barButtonHeight, 0);
                _readOnlyButton.Padding = Padding.Empty;
            }
            foreach (var squareButton in new[] { _pinButton, _miniButton })
            {
                squareButton.MinimumSize = new Size(_barButtonHeight, _barButtonHeight);
                squareButton.MaximumSize = new Size(_barButtonHeight, 0);
                squareButton.Padding = Padding.Empty;
            }
            SetCommandButtonTexts(); // the compact buttons' own padding and size
            _topBar.PerformLayout();
            UpdateBarCompactness();
        }

        /// <summary>A title-bar button styled like Full Screen, in its own right-docked padded host.</summary>
        private static (Panel Host, Button Button) CreateBarButton(Action onClick)
        {
            var host = new Panel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };
            var button = new NoFocusButton
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(42, 42, 48),
                ForeColor = Color.FromArgb(240, 240, 245),
                Font = CreateUiFont(9f),
                TextAlign = ContentAlignment.MiddleCenter,
                UseCompatibleTextRendering = false,
                Cursor = Cursors.Hand,
                TabStop = false
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(68, 68, 76);
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(62, 62, 70);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(78, 78, 88);
            button.Click += (_, _) => onClick();
            host.Controls.Add(button);
            return (host, button);
        }

        private void RequestShortcut(string shortcut)
        {
            if (!_input.AllowInput) return;
            ShortcutRequested?.Invoke(shortcut);
            // Hand the keyboard to the session so the switcher or Start menu can be used right away.
            try { _axHost.Focus(); } catch { /* not connected yet */ }
        }

        private void ToggleAudioMuted()
        {
            _audioMuted = !_audioMuted;
            ApplyAudioMute();
            UpdateMuteButton();
            DiagnosticLog?.Invoke(_audioMuted ? "已静音子会话。" : "已打开子会话声音。");
        }

        /// <summary>Muted when the user muted it, and always while the preview is hidden or not the active window.</summary>
        private void ApplyAudioMute() => _audioMuter.SetMuted(_audioMuted || !_input.Visible || !_isActiveWindow);

        private bool _isActiveWindow;

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            _isActiveWindow = true;
            ApplyAudioMute();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            _isActiveWindow = false;
            ApplyAudioMute();
        }

        private void UpdateMuteButton()
        {
            // Segoe MDL2 Assets: E74F Mute, E767 Volume.
            _muteButton.Text = _audioMuted ? "\uE74F" : "\uE767";
            _muteButton.ForeColor = _audioMuted ? BarMutedForeground : Color.FromArgb(240, 240, 245);
            _barToolTip.SetToolTip(_muteButton, Loc.Get(_audioMuted ? "Child_PreviewUnmuteTip" : "Child_PreviewMuteTip"));
        }

        private void ToggleTopMost()
        {
            _isTopMost = !_isTopMost;
            ApplyTopMostState();
            UpdatePinButton();
        }

        private void ApplyTopMostState()
        {
            var desired = _isTopMost && _input.Visible && !_isFullScreen;
            if (TopMost != desired)
                TopMost = desired;
        }

        private void UpdatePinButton()
        {
            // Segoe MDL2 Assets: E718 Pin, E77A Unpin.
            _pinButton.Text = _isTopMost ? "\uE77A" : "\uE718";
            _pinButton.BackColor = _isTopMost ? Color.FromArgb(37, 99, 235) : Color.FromArgb(42, 42, 48);
            _pinButton.FlatAppearance.BorderColor = _isTopMost ? Color.FromArgb(59, 130, 246) : Color.FromArgb(68, 68, 76);
            _pinButton.ForeColor = _isTopMost ? Color.White : Color.FromArgb(220, 220, 228);
            _barToolTip.SetToolTip(_pinButton, Loc.Get(_isTopMost ? "Child_PreviewUnpinTip" : "Child_PreviewPinTip"));
        }

        private void ToggleMiniMode()
        {
            if (!_input.Visible || IsDisposed) return;

            if (!_isMiniMode)
            {
                if (_isFullScreen)
                    ExitFullScreen();

                _savedNormalStateBeforeMini = WindowState;
                if (WindowState == FormWindowState.Normal && Opacity > 0.5 && Location.X > -10000)
                {
                    _savedNormalLocationBeforeMini = Location;
                    _savedNormalSizeBeforeMini = Size;
                }
                else
                {
                    _savedNormalLocationBeforeMini = _lastVisibleLocation;
                    _savedNormalSizeBeforeMini = _lastVisibleSize;
                }
                _savedTopMostBeforeMini = _isTopMost;

                _isMiniMode = true;
                _isTopMost = true;
                ApplyMiniModeChrome();

                var screen = Screen.FromControl(this);
                var miniBounds = ComputeMiniWindowBounds(
                    _desktopWidth,
                    _desktopHeight,
                    _topBar.Height,
                    borderThickness: 1,
                    screen.WorkingArea,
                    targetViewportWidth: ScalePx(420),
                    margin: ScalePx(20));

                SuspendLayout();
                WindowState = FormWindowState.Normal;
                MinimumSize = new Size(ScalePx(240), ScalePx(135) + _topBar.Height + 2);
                Bounds = miniBounds;
                ResumeLayout(performLayout: true);

                ApplyTopMostState();
                UpdatePinButton();
                UpdateMiniButton();
                UpdateWindowChromeState();
                LayoutViewport();
                BeginInvoke(() => LayoutViewport());
            }
            else
            {
                _isMiniMode = false;
                _isTopMost = _savedTopMostBeforeMini;
                ApplyMiniModeChrome();

                SuspendLayout();
                MinimumSize = new Size(ScalePx(480), ScalePx(320));
                WindowState = FormWindowState.Normal;
                if (!_savedNormalSizeBeforeMini.IsEmpty)
                {
                    Size = _savedNormalSizeBeforeMini;
                    Location = _savedNormalLocationBeforeMini;
                }
                ResumeLayout(performLayout: true);

                if (_savedNormalStateBeforeMini == FormWindowState.Maximized)
                {
                    var screen = Screen.FromControl(this);
                    var wa = screen.WorkingArea;
                    MaximizedBounds = new Rectangle(wa.Left - screen.Bounds.Left, wa.Top - screen.Bounds.Top, wa.Width, wa.Height);
                    WindowState = FormWindowState.Maximized;
                }

                ApplyTopMostState();
                UpdatePinButton();
                UpdateMiniButton();
                UpdateWindowChromeState();
                LayoutViewport();
                BeginInvoke(() => LayoutViewport());
            }
        }

        private void ApplyMiniModeChrome()
        {
            var showFullControls = !_isMiniMode;
            _muteHost.Visible = showFullControls;
            _gameMouseHost.Visible = showFullControls;
            _startHost.Visible = showFullControls;
            _switcherHost.Visible = showFullControls;
            _fullScreenHost.Visible = showFullControls;
            _minimizeButton.Visible = showFullControls;
            _maximizeButton.Visible = showFullControls;
            _titleLabel.Visible = showFullControls && _barLevel < 2;
            ApplyTopBarDpiLayout();
        }

        private void UpdateMiniButton()
        {
            // Segoe MDL2 Assets: E8A7 OpenInNewWindow (PiP), E73F BackToWindow (Restore).
            _miniButton.Text = _isMiniMode ? "\uE73F" : "\uE8A7";
            _miniButton.BackColor = _isMiniMode ? Color.FromArgb(37, 99, 235) : Color.FromArgb(42, 42, 48);
            _miniButton.FlatAppearance.BorderColor = _isMiniMode ? Color.FromArgb(59, 130, 246) : Color.FromArgb(68, 68, 76);
            _miniButton.ForeColor = _isMiniMode ? Color.White : Color.FromArgb(220, 220, 228);
            _barToolTip.SetToolTip(_miniButton, Loc.Get(_isMiniMode ? "Child_PreviewExitMiniTip" : "Child_PreviewMiniTip"));
        }

        /// <summary>
        /// Direct view: the agent captures the session display at its full frame rate into shared memory and
        /// <see cref="_directView"/> draws it over the Remote Desktop picture, which keeps handling input.
        /// </summary>
        private void SetDirectView(bool enabled)
        {
            if (enabled == _directViewEnabled) return;
            if (enabled)
            {
                if (!_gameMouseAgentReady)
                {
                    DiagnosticLog?.Invoke("子会话代理未连接，无法开启直连画面。");
                    return;
                }
                var name = $"OKManager_DirectView_{Environment.ProcessId}_{++_directViewCounter}";
                try
                {
                    _directView.Start(ChildSessionFrameBuffer.Create(name, Math.Max(_desktopWidth, 1), Math.Max(_desktopHeight, 1)));
                }
                catch (Exception ex)
                {
                    DiagnosticLog?.Invoke($"直连画面共享内存创建失败：{ex.Message}");
                    return;
                }
                _directViewEnabled = true;
                if (!_directView.AttachInside(_axHost))
                    DiagnosticLog?.Invoke("直连画面：未找到远程桌面输入窗口，鼠标点击可能无法传到子会话。");
                DirectViewStreamChanged?.Invoke(name);
                DiagnosticLog?.Invoke("已开启直连画面。");
            }
            else
            {
                _directViewEnabled = false;
                DirectViewStreamChanged?.Invoke(null);
                _directView.Stop();
                _directView.Detach(_viewportHost);
                DiagnosticLog?.Invoke("已关闭直连画面。");
            }
        }

        /// <summary>FPS display: the agent reports how many frames the session draws each second, shown in the title bar.</summary>
        private void SetFpsDisplay(bool enabled)
        {
            if (enabled == _fpsEnabled) return;
            if (enabled && !_gameMouseAgentReady)
            {
                DiagnosticLog?.Invoke("子会话代理未连接，无法显示帧率。");
                return;
            }
            _fpsEnabled = enabled;
            _sessionFps = null;
            FpsDisplayChanged?.Invoke(enabled);
            UpdateResolutionLabel();
        }


        /// <summary>The session's GPUs and resolution, plus the session's frame rate while the FPS display is on.</summary>
        private void UpdateResolutionLabel()
        {
            var text = ResolutionLabelText(!_fpsEnabled ? null : _sessionFps is { } fps ? $"{fps:0}" : "--");
            if (_resolutionLabel.Text == text) return;
            _resolutionLabel.Text = text;
            // Without the frame rate, which changes every second and would make the tooltip flicker.
            var tip = ResolutionLabelText(null);
            if (_barToolTip.GetToolTip(_resolutionLabel) != tip)
                _barToolTip.SetToolTip(_resolutionLabel, tip);
        }

        /// <summary>
        /// On: a lighter grey with a brighter border, next to the off state's dark grey. No accent colour, so the
        /// title bar stays quiet; the ◉ / ○ mark says which state it is.
        /// </summary>
        private static void StyleToggleButton(Button button, bool on)
        {
            button.BackColor = on ? Color.FromArgb(70, 70, 78) : Color.FromArgb(42, 42, 48);
            button.ForeColor = on ? Color.FromArgb(250, 250, 252) : Color.FromArgb(200, 200, 208);
            button.FlatAppearance.BorderColor = on ? Color.FromArgb(120, 120, 130) : Color.FromArgb(68, 68, 76);
            button.FlatAppearance.MouseOverBackColor = on ? Color.FromArgb(84, 84, 94) : Color.FromArgb(62, 62, 70);
        }

        private string ResolutionLabelText(string? fps)
        {
            // "Display RTX 4070 Ti  ·  Game RTX 5090 Laptop GPU  ·  1920 × 1080"
            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(_gpuText)) parts.Add(Loc.Format("Child_PreviewDisplayGpu", _gpuText));
            if (!string.IsNullOrEmpty(_gameGpuText)) parts.Add(Loc.Format("Child_PreviewGameGpu", _gameGpuText));
            parts.Add(_resolutionText);
            var text = string.Join("  ·  ", parts);
            return fps is null ? text : $"{text}  ·  {fps} FPS";
        }

        private void ToggleReadOnly()
        {
            var wasGaming = _input.GameMouse;
            _input.Toggle(readOnly: true);
            RefreshInputMode(wasGaming);
        }

        private void RefreshInputMode(bool wasGaming)
        {
            if (wasGaming && !_input.GameMouse)
            {
                _altReleased = false;
                _gameMouseTimer.Stop();
                _gameMouse.Release();
                UpdateGameMouseButton();
            }
            ApplyReadOnlyState();
            UpdateReadOnlyButton();
            DiagnosticLog?.Invoke(_input.ReadOnly ? "已开启只读模式。" : "已关闭只读模式。");
        }

        private void ApplyReadOnlyState()
        {
            _startButton.Enabled = _switcherButton.Enabled = _gameMouseButton.Enabled = _input.AllowInput;
            if (_axHost is null || _axHost.IsDisposed || !_axHost.IsHandleCreated)
                return;

            EnableWindow(_axHost.Handle, _input.AllowInput);
            if (_input.ReadOnly && IsSessionViewFocused())
            {
                ActiveControl = null;
                if (IsHandleCreated)
                    SetFocus(Handle);
            }
        }

        private void UpdateReadOnlyButton()
        {
            if (_input.ReadOnly)
            {
                ReplaceControlFont(_readOnlyButton, CreateUiFont(9f));
                _readOnlyButton.Text = $"◉  {Loc.Get("Child_PreviewReadOnly")}";
            }
            else
            {
                ReplaceControlFont(_readOnlyButton, new Font("Segoe MDL2 Assets", 10.5f, FontStyle.Regular));
                _readOnlyButton.Text = "\uE890";
            }
            StyleToggleButton(_readOnlyButton, _input.ReadOnly);
            _barToolTip.SetToolTip(_readOnlyButton, Loc.Get(_input.ReadOnly ? "Child_PreviewReadOnlyOnTip" : "Child_PreviewReadOnlyOffTip"));
            // The button switches between a compact icon and a labeled pill; re-lay out the title bar.
            if (_topBar is not null) ApplyTopBarDpiLayout();
        }

        private void ToggleGameMouse()
        {
            if (!_input.AllowInput) return;
            _input.Toggle(readOnly: false);
            _altReleased = false;
            if (_input.GameMouse)
            {
                _gameMouseTimer.Start();
                // Hand the mouse to the session right away, the same as clicking into it.
                try { _axHost.Focus(); } catch { /* not connected yet */ }
            }
            else
            {
                _gameMouseTimer.Stop();
                _gameMouse.Release();
            }
            UpdateGameMouseButton();
            DiagnosticLog?.Invoke(_input.GameMouse ? "已开启游戏鼠标模式。" : "已关闭游戏鼠标模式。");
        }

        /// <summary>
        /// Locks the mouse while game mouse mode is on, an agent is connected, the session view has keyboard focus and
        /// the session hides its cursor (a game turning its camera). Holding Alt, or the game showing its cursor
        /// (a menu), gives the normal mouse back.
        /// </summary>
        private void UpdateGameMouseCapture()
        {
            const int VK_MENU = 0x12;
            var focused = _input.GameMouse
                          && _input.AllowInput
                          && _gameMouseAgentReady
                          && Visible
                          && WindowState != FormWindowState.Minimized
                          && GetForegroundWindow() == Handle
                          && IsSessionViewFocused();
            if (!focused)
            {
                _altReleased = false;
                _gameMouse.Update(false, Rectangle.Empty);
                return;
            }

            if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0)
            {
                if (!_altReleased)
                {
                    _altReleased = true;
                    _gameMouse.Release(centerCursor: true);
                }
                return;
            }
            _altReleased = false;

            if (_sessionCursorVisible)
            {
                // A menu: the session's own cursor is in use, so the normal mouse is what points and clicks.
                _gameMouse.Update(false, Rectangle.Empty);
                return;
            }

            var bounds = Rectangle.Intersect(
                _axHost.RectangleToScreen(_axHost.ClientRectangle),
                _viewportHost.RectangleToScreen(_viewportHost.ClientRectangle));
            _gameMouse.Update(true, bounds);
        }

        private bool IsSessionViewFocused()
        {
            if (_axHost is null || _axHost.IsDisposed || !_axHost.IsHandleCreated)
                return false;
            var focus = GetFocus();
            return focus != IntPtr.Zero && (focus == _axHost.Handle || IsChild(_axHost.Handle, focus));
        }

        private void UpdateGameMouseButton()
        {
            _gameMouseButton.Text = _input.GameMouse
                ? $"◉  {Loc.Get("Child_PreviewGameMouseOn")}"
                : $"○  {Loc.Get("Child_PreviewGameMouse")}";
            StyleToggleButton(_gameMouseButton, _input.GameMouse);
            _barToolTip.SetToolTip(_gameMouseButton, Loc.Get(_input.GameMouse ? "Child_PreviewGameMouseOnTip" : "Child_PreviewGameMouseOffTip"));
            // The label changes width; re-lay out the title bar.
            if (_topBar is not null) ApplyTopBarDpiLayout();
        }

        private int _barLevel;
        private int _barButtonHeight;
        private bool _updatingCompactness;

        /// <summary>
        /// Start and Switch window are always square icons (the names are in their tooltips); Full screen shows its
        /// name too, until the bar is short of room.
        /// </summary>
        private void SetCommandButtonTexts()
        {
            _fullScreenButton.Text = _barLevel >= 1 ? "⛶" : $"⛶  {Loc.Get("Child_PreviewFullScreen")}";
            _switcherButton.Text = "⧉";
            _startButton.Text = "⊞";
            foreach (var button in new[] { _fullScreenButton, _switcherButton, _startButton })
            {
                var compact = button != _fullScreenButton || _barLevel >= 1;
                var width = compact ? _barButtonHeight : ScalePx(84);
                button.MinimumSize = new Size(width, _barButtonHeight);
                button.MaximumSize = compact ? new Size(_barButtonHeight, 0) : Size.Empty;
                // A square button has no room for the side padding: with it the glyph does not fit and is not drawn.
                button.Padding = compact ? Padding.Empty : new Padding(ScalePx(12), 0, ScalePx(12), 0);
            }
        }

        /// <summary>
        /// Fits the title bar to the window: 0 shows everything; 1 turns Full screen into a square icon like Start and
        /// Switch window (its tooltip keeps the name); 2 also drops the "Child Session" title. The GPU and resolution
        /// text takes what is left and ends in "…". The window cannot get narrower than level 2 needs, so the buttons
        /// never run over the title.
        /// </summary>
        private void UpdateBarCompactness()
        {
            if (_updatingCompactness || _topBar is null || _resolutionLabel is null || _barButtonHeight <= 0) return;
            if (_isMiniMode)
            {
                var miniMinW = ScalePx(240);
                var miniMinH = ScalePx(135) + _topBar.Height + 2;
                if (MinimumSize.Width != miniMinW || MinimumSize.Height != miniMinH)
                    MinimumSize = new Size(miniMinW, miniMinH);
                return;
            }
            _updatingCompactness = true;
            _topBar.SuspendLayout();
            try
            {
                var available = _topBar.ClientSize.Width;
                var chosen = 2;
                var neededAtLevel2 = 0;
                for (var level = 2; level >= 0; level--)
                {
                    ApplyBarLevel(level);
                    var needed = NeededBarWidth();
                    if (level == 2) neededAtLevel2 = needed;
                    var infoRoom = level < 2 ? ScalePx(200) : ScalePx(40);
                    if (needed + infoRoom <= available) chosen = level;
                }
                ApplyBarLevel(chosen);
                var minWidth = Math.Max(ScalePx(480), neededAtLevel2 + ScalePx(40));
                if (MinimumSize.Width != minWidth)
                    MinimumSize = new Size(minWidth, MinimumSize.Height);
            }
            finally
            {
                _topBar.ResumeLayout(true);
                _updatingCompactness = false;
            }
        }

        private void ApplyBarLevel(int level)
        {
            _barLevel = level;
            SetCommandButtonTexts();
            _titleLabel.Visible = level < 2;
        }

        /// <summary>Width of everything in the title bar except the GPU and resolution text.</summary>
        private int NeededBarWidth()
        {
            var width = _iconBox.Width + (_titleLabel.Visible ? _titleLabel.Width : 0)
                        + _closeButton.Width + _maximizeButton.Width + _minimizeButton.Width;
            foreach (var (host, button) in new[] { (_fullScreenHost, _fullScreenButton), (_miniHost, _miniButton), (_pinHost, _pinButton), (_switcherHost, _switcherButton), (_startHost, _startButton), (_gameMouseHost, _gameMouseButton), (_readOnlyHost, _readOnlyButton), (_muteHost, _muteButton) })
            {
                if (!host.Visible) continue;
                width += button.GetPreferredSize(Size.Empty).Width + host.Padding.Horizontal;
            }
            return width;
        }

        private void UpdatePreviewLocalization()
        {
            var oldTipFont = _barToolTipFont;
            _barToolTipFont = CreateUiFont(9f);
            oldTipFont.Dispose();
            ReplaceControlFont(_titleLabel, CreateUiFont(9.5f));
            ReplaceControlFont(_resolutionLabel, CreateUiFont(8.5f));
            ReplaceControlFont(_fullScreenButton, CreateUiFont(9f));
            ReplaceControlFont(_gameMouseButton, CreateUiFont(9f));

            Text = Loc.Get("Child_PreviewWindowTitle"); // the taskbar keeps the full name
            _titleLabel.Text = Loc.Get("Child_PreviewTitleShort");
            SetCommandButtonTexts();
            _barToolTip.SetToolTip(_fullScreenButton, Loc.Get("Child_PreviewFullScreen"));
            _barToolTip.SetToolTip(_switcherButton, Loc.Get("Child_PreviewSwitchWindowTip"));
            _barToolTip.SetToolTip(_startButton, Loc.Get("Child_PreviewStartTip"));
            UpdateGameMouseButton();
            UpdateReadOnlyButton();
            UpdateMuteButton();
            UpdatePinButton();
            UpdateMiniButton();
            ApplyTopBarDpiLayout();
            _exitOverlay.UpdateLocalization();
            if (_isFullScreen && !_fullScreenBounds.IsEmpty)
            {
                _exitOverlay.PositionAtTopCenter(_fullScreenBounds);
            }
        }

        private const TextFormatFlags BarToolTipTextFlags =
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        private void OnBarToolTipPopup(object? sender, PopupEventArgs e)
        {
            var text = e.AssociatedControl is not null ? _barToolTip.GetToolTip(e.AssociatedControl) : null;
            if (string.IsNullOrEmpty(text)) return;

            var padX = ScalePx(8);
            var padY = ScalePx(5);
            var maxWidth = ScalePx(360);
            using var g = e.AssociatedControl?.CreateGraphics() ?? CreateGraphics();
            var textSize = TextRenderer.MeasureText(g, text, _barToolTipFont, new Size(maxWidth, int.MaxValue), BarToolTipTextFlags);
            e.ToolTipSize = new Size(textSize.Width + padX * 2 + ScalePx(2), textSize.Height + padY * 2);
        }

        private void OnBarToolTipDraw(object? sender, DrawToolTipEventArgs e)
        {
            using var bgBrush = new SolidBrush(Color.FromArgb(36, 36, 42));
            using var borderPen = new Pen(Color.FromArgb(72, 72, 82));
            e.Graphics.FillRectangle(bgBrush, e.Bounds);
            e.Graphics.DrawRectangle(borderPen, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);

            var padX = ScalePx(8);
            var padY = ScalePx(5);
            var textBounds = new Rectangle(
                e.Bounds.X + padX,
                e.Bounds.Y + padY,
                Math.Max(1, e.Bounds.Width - padX * 2),
                Math.Max(1, e.Bounds.Height - padY * 2));
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, _barToolTipFont, textBounds, Color.FromArgb(240, 240, 245), BarToolTipTextFlags);
        }

        private static void ReplaceControlFont(Control control, Font newFont)
        {
            var oldFont = control.Font;
            control.Font = newFont;
            if (oldFont is not null && !ReferenceEquals(oldFont, DefaultFont) && !ReferenceEquals(oldFont, control.Parent?.Font))
                oldFont.Dispose();
        }

        private RdpAxHost CreateAxHost()
        {
            var host = new RdpAxHost(_clsid)
            {
                Dock = DockStyle.None
            };

            ((System.ComponentModel.ISupportInitialize)host).BeginInit();
            _viewportHost.Controls.Add(host);
            ((System.ComponentModel.ISupportInitialize)host).EndInit();
            LayoutViewport(host);
            return host;
        }

        private void LayoutViewport(Control? target = null)
        {
            var host = target ?? _axHost;
            if (host is null || host.IsDisposed || _viewportHost is null || _viewportHost.IsDisposed)
                return;

            var containerSize = _viewportHost.ClientSize;
            var bounds = ComputeScaledViewportBounds(containerSize, _desktopWidth, _desktopHeight);
            if (!bounds.IsEmpty)
            {
                // Apply SmartSizing / ZoomLevel transitions BEFORE setting host.Bounds so mstscax
                // recalculates downscaling cleanly when shrinking or moving to a narrower portrait monitor.
                var smartSizingFlipped = ApplyViewportScaling(containerSize, host as RdpAxHost, ref bounds);
                if (host.Bounds != bounds)
                {
                    host.Bounds = bounds;
                }
                else if (smartSizingFlipped)
                {
                    host.PerformLayout();
                }

                if (_directView is not null)
                {
                    if (_directView.IsAttachedInside) _directView.Reposition(bounds.Size);
                    else if (_directView.Bounds != bounds) _directView.Bounds = bounds;
                }

                if (_viewportSettleTimer is not null && !IsDisposed && _directView is { IsAttachedInside: true })
                {
                    _viewportSettleTimer.Stop();
                    _viewportSettleTimer.Start();
                }
            }
        }

        private bool ApplyViewportScaling(Size containerSize, RdpAxHost? target, ref Rectangle bounds)
        {
            var host = target ?? _axHost;
            if (host is null || host.IsDisposed || !host.IsHandleCreated || TryGetConnectedState() != 1)
                return false;
            if (host.TryGetOcx() is not { } ocx)
                return false;

            var (useSmartSizing, zoomLevel) = ComputeRdpScaling(containerSize, _desktopWidth, _desktopHeight);
            if (_lastSmartSizing == useSmartSizing && _lastAppliedZoomLevel == zoomLevel)
            {
                if (!useSmartSizing && _lastAppliedZoomLevel > 100u)
                {
                    var exactW = Math.Clamp((int)Math.Floor(_desktopWidth * (_lastAppliedZoomLevel / 100.0)), 1, containerSize.Width);
                    var exactH = Math.Clamp((int)Math.Floor(_desktopHeight * (_lastAppliedZoomLevel / 100.0)), 1, containerSize.Height);
                    bounds = new Rectangle((containerSize.Width - exactW) / 2, (containerSize.Height - exactH) / 2, exactW, exactH);
                }
                return false;
            }

            try
            {
                var previousSmartSizing = _lastSmartSizing;
                dynamic rdp = ocx;
                dynamic adv = rdp.AdvancedSettings9;
                if (useSmartSizing)
                {
                    // ZoomLevel must be reset to 100 before enabling SmartSizing (mutually exclusive).
                    TrySetZoomLevel(ocx, 100u);
                    if (!(bool)adv.SmartSizing)
                    {
                        adv.SmartSizing = true;
                    }
                }
                else
                {
                    // SmartSizing must be disabled before setting ZoomLevel > 100 (mutually exclusive).
                    if ((bool)adv.SmartSizing)
                    {
                        adv.SmartSizing = false;
                    }
                    var appliedZoom = TrySetZoomLevel(ocx, zoomLevel);
                    if (appliedZoom > 100u)
                    {
                        var exactW = Math.Clamp((int)Math.Floor(_desktopWidth * (appliedZoom / 100.0)), 1, containerSize.Width);
                        var exactH = Math.Clamp((int)Math.Floor(_desktopHeight * (appliedZoom / 100.0)), 1, containerSize.Height);
                        bounds = new Rectangle((containerSize.Width - exactW) / 2, (containerSize.Height - exactH) / 2, exactW, exactH);
                    }
                    zoomLevel = appliedZoom;
                }
                _lastSmartSizing = useSmartSizing;
                _lastAppliedZoomLevel = zoomLevel;
                DiagnosticLog?.Invoke($"子会话视图缩放: container={containerSize.Width}x{containerSize.Height}, smartSizing={useSmartSizing}, zoom={zoomLevel}%");
                return previousSmartSizing != useSmartSizing;
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"子会话视图缩放异常（忽略）: {ex.Message}");
                return false;
            }
        }

        private uint TrySetZoomLevel(object ocx, uint zoomPercent)
        {
            if (ocx is not IMsRdpExtendedSettings extended)
                return zoomPercent;

            try
            {
                object val = zoomPercent;
                extended.set_Property("ZoomLevel", ref val);
                if (extended.get_Property("ZoomLevel") is uint actual && actual >= 100u)
                    return actual;
                return zoomPercent;
            }
            catch
            {
                // Some mstscax versions only accept discrete 25% steps (100, 125, 150, ...).
                try
                {
                    uint stepped = 100u;
                    foreach (var step in SupportedRdpZoomSteps)
                    {
                        if (step <= zoomPercent)
                            stepped = step;
                        else
                            break;
                    }
                    object val = stepped;
                    extended.set_Property("ZoomLevel", ref val);
                    return stepped;
                }
                catch
                {
                    return 100u;
                }
            }
        }

        private void RecreateAxHost()
        {
            _directView.Detach(_viewportHost);
            try
            {
                _axHost.DetachEvents();
                _viewportHost.Controls.Remove(_axHost);
                _axHost.Dispose();
            }
            catch
            {
                // Best-effort cleanup of stale COM ActiveX control.
            }

            _axHost = CreateAxHost();
            _directView.BringToFront();
        }

        private short TryGetConnectedState()
        {
            try
            {
                dynamic rdp = _axHost.Ocx;
                return (short)rdp.Connected;
            }
            catch
            {
                return 0;
            }
        }

        public bool ConnectChildSession(int width, int height, bool showPreview, RdpLoopbackCredential? credential = null)
        {
            // Keep the host window active (not minimized) so DWM continues rendering in the Child Session.
            Show();
            SetPreviewVisible(showPreview);

            _axHost.CreateControl();
            ApplyReadOnlyState();

            var connectedState = TryGetConnectedState();
            if (connectedState == 1 && ChildSessionEnvironmentService.TryGetChildSessionId().HasValue)
            {
                _axHost.AttachEvents(_eventSink);
                DiagnosticLog?.Invoke("检测到本地回环 RDP 子会话已处于连接状态，直接复用当前会话。");
                return true;
            }

            if (connectedState != 0)
            {
                DiagnosticLog?.Invoke($"检测到 RDP 控件残留状态 (Connected={connectedState})，正在重建控件后重新连接...");
                try
                {
                    dynamic existingRdp = _axHost.Ocx;
                    existingRdp.Disconnect();
                }
                catch
                {
                    // Ignore disconnect errors before recreating the ActiveX control.
                }

                RecreateAxHost();
                _axHost.CreateControl();
                ApplyReadOnlyState();
            }

            try
            {
                ConfigureAndConnect(width, height, credential);
            }
            catch (COMException ex)
            {
                DiagnosticLog?.Invoke($"RDP COM 调用异常 ({ex.Message})，正在重建控件并重试连接...");
                RecreateAxHost();
                _axHost.CreateControl();
                ApplyReadOnlyState();
                ConfigureAndConnect(width, height, credential);
            }

            return false;
        }

        private void ConfigureAndConnect(int width, int height, RdpLoopbackCredential? credential)
        {
            _axHost.AttachEvents(_eventSink);

            dynamic rdp = _axHost.Ocx;

            EnsureLocalhostRdpCertificateTrusted();

            // Enable Child Session loopback mode via official IMsRdpExtendedSettings interface.
            if (rdp is IMsRdpExtendedSettings extended)
            {
                object enableChild = true;
                extended.set_Property("ConnectToChildSession", ref enableChild);
                DiagnosticLog?.Invoke("已设置 ConnectToChildSession = true。");
            }
            else
            {
                DiagnosticLog?.Invoke("警告: RDP 控件未实现 IMsRdpExtendedSettings。");
            }

            rdp.Server = "localhost";
            rdp.DesktopWidth = width;
            rdp.DesktopHeight = height;
            rdp.ColorDepth = 32;
            _desktopWidth = width;
            _desktopHeight = height;
            _lastSmartSizing = null;
            _lastAppliedZoomLevel = 100u;
            _resolutionText = $"{width} × {height}";
            UpdateResolutionLabel();
            ApplyTopBarDpiLayout();
            if (!_hasUserSizedWindow)
            {
                var wa = (Screen.PrimaryScreen ?? Screen.FromControl(this)).WorkingArea;
                _lastVisibleSize = ComputeInitialWindowSize(_desktopWidth, _desktopHeight, _topBar.Height, borderThickness: 1, wa);
                _lastVisibleLocation = new Point(
                    wa.Left + Math.Max(0, (wa.Width - _lastVisibleSize.Width) / 2),
                    wa.Top + Math.Max(0, (wa.Height - _lastVisibleSize.Height) / 2));
                if (_input.Visible && !_isFullScreen && WindowState == FormWindowState.Normal)
                {
                    Size = _lastVisibleSize;
                    Location = _lastVisibleLocation;
                }
            }

            // Apply credentials from Credential Manager or the native prompt. The password may be
            // blank: EnsureLoopbackCredentialAsync only lets one through when Windows allows
            // blank-password remote logons.
            _activeCredential = null;
            if (credential is not null && !string.IsNullOrWhiteSpace(credential.UserName) && credential.Password is not null)
            {
                if (TryApplyLoopbackCredential(rdp, credential.UserName, credential.Password, credential.LoadedFromTarget))
                {
                    _activeCredential = credential;
                }
            }
            else
            {
                TryApplySavedLoopbackCredentials(rdp);
            }

            try
            {
                // Keep Windows key combinations (Win, Alt+Tab, etc.) on the local host even in full-screen mode.
                // 0 = Apply key combinations only at the local computer.
                dynamic secured = rdp.SecuredSettings2;
                secured.KeyboardHookMode = 0;
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"配置 KeyboardHookMode 失败（忽略）: {ex.Message}");
            }

            try
            {
                dynamic adv = rdp.AdvancedSettings9;
                adv.EnableCredSspSupport = true;
                adv.AuthenticationLevel = 0u;
                adv.SmartSizing = true;
                adv.DisplayConnectionBar = false;
                adv.RedirectDrives = false;
                adv.RedirectPrinters = false;
                // Play the session's sound here; the preview's mute button mutes it through this process's
                // volume (ProcessAudioMuter), which needs no reconnect, and it is muted while the preview is hidden.
                adv.AudioRedirectionMode = 0;
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"配置 AdvancedSettings9 失败: {ex.Message}");
                // Fallback to AdvancedSettings7/2 if older mstscax version.
                try
                {
                    dynamic adv2 = rdp.AdvancedSettings2;
                    adv2.SmartSizing = true;
                }
                catch { }
            }

            try
            {
                // Loopback has no bandwidth limit: declare a LAN link so network auto-detect never
                // lowers quality or frame rate. Must be set before Connect().
                dynamic adv = rdp.AdvancedSettings9;
                adv.BandwidthDetection = false;
                adv.NetworkConnectionType = 6u; // CONNECTION_TYPE_LAN
                DiagnosticLog?.Invoke("已设置 NetworkConnectionType = LAN。");
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"配置 NetworkConnectionType 失败（忽略）: {ex.Message}");
            }

            try
            {
                // No persistent bitmap cache (%LOCALAPPDATA%\Microsoft\Terminal Server Client\Cache). The client
                // offers its tiles to the session at connect; when that file is stale or damaged, text and icons
                // are drawn from the wrong tiles and the preview turns to blocky garbage over an intact wallpaper.
                // Loopback has no bandwidth to save, so the cache only adds that risk.
                dynamic adv = rdp.AdvancedSettings9;
                adv.BitmapPersistence = 0;
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"关闭 RDP 持久位图缓存失败（忽略）: {ex.Message}");
            }

            TryEnableCredentialSaving(rdp);
            LayoutViewport();

            rdp.Connect();
        }

        /// <summary>
        /// Enables IMsRdpClientNonScriptable4::AllowCredentialSaving so the Windows Security
        /// credential prompt displays and honors "Remember me", saving TERMSRV/localhost to
        /// Windows Credential Manager for subsequent unattended Child Session logins.
        /// </summary>
        private unsafe void TryEnableCredentialSaving(object ocx)
        {
            var iidNonScriptable4 = new Guid("f50fa8aa-1c7d-4f59-b15c-a90cacae1fcb");
            IntPtr pUnk = IntPtr.Zero;
            IntPtr pNonScriptable4 = IntPtr.Zero;
            try
            {
                pUnk = Marshal.GetIUnknownForObject(ocx);
                int qiHr = Marshal.QueryInterface(pUnk, in iidNonScriptable4, out pNonScriptable4);
                if (qiHr != 0 || pNonScriptable4 == IntPtr.Zero)
                {
                    DiagnosticLog?.Invoke($"RDP 控件不支持 IMsRdpClientNonScriptable4 (0x{qiHr:X8})，无法启用凭据保存。");
                    return;
                }

                // IMsRdpClientNonScriptable4 vtable slot 45 = put_AllowCredentialSaving(VARIANT_BOOL).
                const int putAllowCredentialSavingSlot = 45;
                IntPtr vtable = Marshal.ReadIntPtr(pNonScriptable4);
                IntPtr fnPtr = Marshal.ReadIntPtr(vtable, putAllowCredentialSavingSlot * IntPtr.Size);
                var putAllowCredentialSaving = (delegate* unmanaged[Stdcall]<IntPtr, short, int>)fnPtr;
                int hr = putAllowCredentialSaving(pNonScriptable4, -1); // VARIANT_TRUE
                if (hr == 0)
                {
                    DiagnosticLog?.Invoke("已启用 AllowCredentialSaving（允许保存 RDP 凭据）。");
                }
                else
                {
                    DiagnosticLog?.Invoke($"设置 AllowCredentialSaving 失败 (0x{hr:X8})。");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"启用 AllowCredentialSaving 异常（忽略）: {ex.Message}");
            }
            finally
            {
                if (pNonScriptable4 != IntPtr.Zero)
                    Marshal.Release(pNonScriptable4);
                if (pUnk != IntPtr.Zero)
                    Marshal.Release(pUnk);
            }
        }

        /// <summary>
        /// Reads saved local RDP credentials from Windows Credential Manager (if present) so
        /// accounts signed in with Windows Hello / PIN can connect to the Child Session unattended.
        /// </summary>
        private bool TryApplySavedLoopbackCredentials(dynamic rdp)
        {
            if (!TryReadSavedLoopbackCredential(out var userName, out var password, out var target))
                return false;

            if (TryApplyLoopbackCredential(rdp, userName, password, target))
            {
                _activeCredential = new RdpLoopbackCredential(userName, password, SaveOnSuccess: false, LoadedFromTarget: target);
                return true;
            }

            return false;
        }

        private bool TryApplyLoopbackCredential(dynamic rdp, string userName, string password, string? sourceTarget)
        {
            try
            {
                var sep = userName.IndexOf('\\');
                if (sep > 0 && sep < userName.Length - 1)
                {
                    rdp.Domain = userName[..sep];
                    rdp.UserName = userName[(sep + 1)..];
                }
                else
                {
                    rdp.UserName = userName;
                }

                dynamic adv2 = rdp.AdvancedSettings2;
                adv2.ClearTextPassword = password;
                var msg = !string.IsNullOrWhiteSpace(sourceTarget)
                    ? $"已从 Windows 凭据管理器加载本地子会话凭据（{sourceTarget}）。"
                    : "已应用当前账户的子会话登录凭据。";
                DiagnosticLog?.Invoke(msg);
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"应用登录凭据失败（忽略）: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Pre-trusts this machine's own Remote Desktop TLS certificate for loopback "localhost"
        /// so CredSSP does not block unattended Child Session startup with a hidden cert warning.
        /// </summary>
        private void EnsureLocalhostRdpCertificateTrusted()
        {
            try
            {
                using var store = new X509Store("Remote Desktop", StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadOnly);
                var cert = store.Certificates
                    .Cast<X509Certificate2>()
                    .OrderByDescending(c => c.NotAfter)
                    .FirstOrDefault();
                if (cert is null) return;

                var hash = cert.GetCertHash(HashAlgorithmName.SHA256);
                using var key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Terminal Server Client\Servers\localhost");
                if (key is null) return;

                if (key.GetValue("CertHash") is byte[] existing && existing.SequenceEqual(hash))
                    return;

                key.SetValue("CertHash", hash, RegistryValueKind.Binary);
                DiagnosticLog?.Invoke("已为本机回环 RDP 信任本地远程桌面证书。");
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"预信任本地 RDP 证书失败（忽略）: {ex.Message}");
            }
        }

        public void DisconnectChildSession()
        {
            ExitFullScreen();
            var connectedState = TryGetConnectedState();
            var needsReset = false;
            try
            {
                dynamic rdp = _axHost.Ocx;
                if (connectedState != 0)
                {
                    rdp.Disconnect();
                }

                // If the control was mid-handshake (e.g. timed out on an auth prompt),
                // Disconnect() may not cancel the pending connection; recreate the ActiveX
                // control so it cannot finish connecting later in the background.
                if (connectedState == 2)
                {
                    needsReset = true;
                }
            }
            catch
            {
                // Recreate the ActiveX control if Disconnect() threw on a bad COM state.
                needsReset = true;
            }

            if (needsReset)
            {
                RecreateAxHost();
            }

            SetPreviewVisible(false);
        }

        public void SetPreviewVisible(bool visible)
        {
            // The RDP host stays alive off-screen. Input permission lasts only for this viewing session.
            var wasInteractive = _input.AllowInput;
            var wasGaming = _input.GameMouse;
            _input.SetVisible(visible);
            if (!visible && wasInteractive)
                RefreshInputMode(wasGaming);
            ApplyAudioMute();
            if (visible)
            {
                RestoreNormalWindow();
            }
            else
            {
                if (!_isFullScreen && WindowState == FormWindowState.Normal && Opacity > 0.5 && Location.X > -10000)
                {
                    _hasUserSizedWindow = true;
                    _lastVisibleLocation = Location;
                    _lastVisibleSize = Size;
                }

                // Exit fullscreen before hiding so the borderless fullscreen window / overlay
                // does not remain on top of the host desktop.
                ExitFullScreen();

                // Keep the window shown off-screen with Opacity=0 rather than minimized
                // so Windows does not suspend Child Session desktop rendering.
                ApplyTopMostState();
                Opacity = 0.0;
                ShowInTaskbar = false;
                WindowState = FormWindowState.Normal;
                Location = new Point(-32000, -32000);
            }
        }

        private void EnterFullScreen()
        {
            if (_isFullScreen || !_input.Visible || IsDisposed)
                return;

            _savedWindowState = WindowState;
            if (WindowState == FormWindowState.Normal && Opacity > 0.5 && Location.X > -10000)
            {
                _lastVisibleLocation = Location;
                _lastVisibleSize = Size;
            }

            var screen = Screen.FromControl(this);
            _fullScreenBounds = screen.Bounds;
            _isFullScreen = true;
            _lastOverlayHoverUtc = DateTime.MinValue;

            SuspendLayout();
            _topBar.Visible = false;
            Padding = Padding.Empty;
            WindowState = FormWindowState.Normal;
            Bounds = _fullScreenBounds;
            ResumeLayout(performLayout: true);
            UpdateWindowChromeState();

            ShowInTaskbar = true;
            Opacity = 1.0;
            Show();
            Activate();
            LayoutViewport();
            BeginInvoke(() => LayoutViewport());

            _exitOverlay.PositionAtTopCenter(_fullScreenBounds);
            if (_exitOverlay.Visible)
            {
                _exitOverlay.Hide();
            }
            _fullScreenHoverTimer.Start();
        }

        private void ExitFullScreen()
        {
            _fullScreenHoverTimer.Stop();
            if (!_exitOverlay.IsDisposed && _exitOverlay.Visible)
            {
                _exitOverlay.Hide();
            }

            TryExitNativeRdpFullScreen();

            if (!_isFullScreen)
                return;

            _isFullScreen = false;
            if (_input.Visible)
            {
                RestoreNormalWindow(_savedWindowState);
            }
            else
            {
                SuspendLayout();
                _topBar.Visible = true;
                ResumeLayout(performLayout: true);
                UpdateWindowChromeState();
            }
        }

        private void UpdateFullScreenExitOverlay()
        {
            if (!_isFullScreen || !_input.Visible || IsDisposed || _exitOverlay.IsDisposed)
            {
                _fullScreenHoverTimer.Stop();
                if (!_exitOverlay.IsDisposed && _exitOverlay.Visible)
                    _exitOverlay.Hide();
                return;
            }

            var foreground = GetForegroundWindow();
            var isHostForeground = IsHandleCreated && (foreground == Handle || (_exitOverlay.IsHandleCreated && foreground == _exitOverlay.Handle));
            if (!isHostForeground && foreground != IntPtr.Zero && IsHandleCreated)
            {
                // ActiveX child HWNDs inside _axHost can hold foreground/focus while user plays inside RDP.
                isHostForeground = IsChild(Handle, foreground);
            }

            _exitOverlay.PositionAtTopCenter(_fullScreenBounds);
            var cursor = Cursor.Position;
            var overlayBounds = _exitOverlay.Bounds;
            var triggerHeight = ScalePx(48);

            var inHoverZone = IsInFullScreenExitTriggerZone(cursor, _fullScreenBounds, overlayBounds.Width, triggerHeight) ||
                              (_exitOverlay.Visible && Rectangle.FromLTRB(
                                  overlayBounds.Left - 48,
                                  _fullScreenBounds.Top,
                                  overlayBounds.Right + 48,
                                  overlayBounds.Bottom + 28).Contains(cursor));
            if (inHoverZone)
            {
                _lastOverlayHoverUtc = DateTime.UtcNow;
            }

            var elapsedMs = _lastOverlayHoverUtc == DateTime.MinValue
                ? double.MaxValue
                : (DateTime.UtcNow - _lastOverlayHoverUtc).TotalMilliseconds;

            var shouldShow = ShouldShowFullScreenExitOverlay(
                cursor,
                _fullScreenBounds,
                overlayBounds,
                _exitOverlay.Visible,
                isHostForeground,
                elapsedMs,
                triggerHeight: triggerHeight);

            if (shouldShow && !_exitOverlay.Visible)
            {
                _exitOverlay.Show(this);
            }
            else if (!shouldShow && _exitOverlay.Visible)
            {
                _exitOverlay.Hide();
            }
        }

        private void RestoreNormalWindow(FormWindowState targetState = FormWindowState.Normal)
        {
            SuspendLayout();
            _topBar.Visible = true;
            WindowState = FormWindowState.Normal;
            Size = _lastVisibleSize;
            Location = _lastVisibleLocation;
            ResumeLayout(performLayout: true);

            ShowInTaskbar = true;
            Opacity = 1.0;
            Show();
            if (targetState == FormWindowState.Maximized)
            {
                var screen = Screen.FromControl(this);
                var wa = screen.WorkingArea;
                MaximizedBounds = new Rectangle(wa.Left - screen.Bounds.Left, wa.Top - screen.Bounds.Top, wa.Width, wa.Height);
                WindowState = FormWindowState.Maximized;
            }
            UpdateWindowChromeState();
            ApplyTopMostState();
            _lastSmartSizing = null;
            Activate();
            LayoutViewport();
            BeginInvoke(() => LayoutViewport());
        }

        private void TryExitNativeRdpFullScreen()
        {
            try
            {
                if (_axHost.TryGetOcx() is { } ocx)
                {
                    dynamic rdp = ocx;
                    if ((bool)rdp.FullScreen)
                    {
                        rdp.FullScreen = false;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"退出子会话全屏失败（忽略）: {ex.Message}");
            }
        }

        public void ForceCloseAndExit()
        {
            _allowClose = true;
            DisconnectChildSession();
            Close();
            Application.ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Loc.LanguageChanged -= OnLanguageChanged;
                _iconImage?.Dispose();
                _fullScreenHoverTimer.Stop();
                _fullScreenHoverTimer.Dispose();
                _viewportSettleTimer.Stop();
                _viewportSettleTimer.Dispose();
                _gameMouseTimer.Stop();
                _gameMouseTimer.Dispose();
                _gameMouse.Dispose();
                _audioMuter.Dispose();
                _barToolTip.Dispose();
                _barToolTipFont.Dispose();
                _directView.Detach(_viewportHost);
                if (!_exitOverlay.IsDisposed)
                {
                    _exitOverlay.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnableWindow(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool bEnable);

        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }
    }
}

/// <summary>
/// The account has no password and Windows' LimitBlankPasswordUse policy refuses blank-password
/// remote logons, so the loopback Child Session sign-in cannot succeed.
/// </summary>
public sealed class BlankPasswordBlockedException()
    : InvalidOperationException(Loc.Get("Child_BlankPasswordBlocked"));
