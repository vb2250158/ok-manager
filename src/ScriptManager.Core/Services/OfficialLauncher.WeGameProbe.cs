using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    internal static long ResourceDay(DateTimeOffset time) => (time.ToUnixTimeSeconds() + 4 * 3600) / 86400;

    // Compare only in memory; never export account or launcher contents.
    internal sealed record ResourceBinding(long Day, string Launcher, string Claims)
    {
        internal static ResourceBinding Capture(string script)
        {
            var folder = Path.GetDirectoryName(Path.GetDirectoryName(script)!)!;
            string Digest(string kind)
            {
                var file = new FileInfo(Path.Combine(folder, kind, WeGameId + ".json"));
                if (!file.Exists || file.Length is <= 0 or > 262144 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw ResourceStopped();
                using var contents = file.OpenRead();
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(contents));
            }
            return new(ResourceDay(DateTimeOffset.UtcNow), Digest("official-launchers"), Digest("claim-profiles"));
        }
    }

    // The runtime may have a wrapper (venv's python.exe). Keep the wrapper's
    // process handle as well as the actual interpreter's non-terminating job.
    // Never enumerate or terminate an unrelated process based on its name.
    private static readonly ResourceInputs DesktopInputs = new(() =>
        WeGameRecovery.IsGameDesktop() && GetForegroundWindow() != 0 &&
        GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(27) >= 0);

    internal static IDisposable EnterDesktopRun() => DesktopInputs.Enter(false);

    internal sealed class ResourceInputs(Func<bool> clear)
    {
        private readonly Lock _sync = new();
        private int _runs;
        private long _generation;
        private bool _reserved;

        // A completed desktop run cannot reclaim input after a later run, even if both are now idle.
        internal long? SoleRun()
        {
            lock (_sync) return _runs == 1 && !_reserved && _pending == null ? _generation : null;
        }

        internal bool PostIfIdle(long generation, Func<bool> post)
        {
            lock (_sync)
                return _generation == generation && _runs == 0 && !_reserved && _pending == null && post();
        }
        private ResourceChild? _pending;
        private sealed class Lease(Action release) : IDisposable
        {
            private Action? _release = release;
            public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
        }

        internal IDisposable Enter(bool reserve)
        {
            lock (_sync)
            {
                // A late exit can be reconciled next time without restarting
                // the manager. A quiet keyboard alone never proves exit.
                if (_pending is { } waiting)
                {
                    if (!waiting.SafeToRelease(clear)) throw Unreleased();
                    waiting.Dispose();
                    _pending = null;
                }
                if (_reserved || reserve && _runs != 1) throw Unreleased();
                if (reserve) _reserved = true;
                else { _runs++; _generation++; }
                return new Lease(() =>
                {
                    lock (_sync)
                    {
                        if (reserve) _reserved = false;
                        else _runs--;
                    }
                });
            }
        }

        internal void Retain(ResourceChild child)
        {
            lock (_sync)
            {
                if (!_reserved || _pending != null) throw Unreleased();
                _pending = child;
            }
        }
    }

    private static InvalidOperationException Unreleased() => new(Loc.Get("WG_ResourceInput"));

    internal sealed class ResourceChild(ResourceInputs gate, string tag, bool reentry, ResourceTrace? trace = null) : IDisposable
    {
        private readonly string _name = FormattableString.Invariant(
            $@"Local\OK_MANAGER_NK_{tag}_{(reentry ? 1 : 0)}_{Environment.ProcessId}_");
        private EventWaitHandle? _cancel, _permit, _release;
        private SafeFileHandle? _job;
        private readonly Process _process = new();
        private bool _started, _granted;

        private EventWaitHandle Unique(string suffix)
        {
            var signal = new EventWaitHandle(false, EventResetMode.ManualReset, _name + suffix, out var created);
            if (created) return signal;
            signal.Dispose();
            throw ResourceStopped();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Accounting
        {
            public long User, Kernel, PeriodUser, PeriodKernel;
            public uint PageFaults, Total, Active, Terminated;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateJobObjectW(nint security, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind,
            out Accounting data, int size, nint returned);

        private Accounting Inspect()
        {
            if (_job == null || !QueryInformationJobObject(_job, 1, out var count, Marshal.SizeOf<Accounting>(), 0))
                throw new Win32Exception();
            return count;
        }

        internal bool SafeToRelease(Func<bool>? clear = null)
        {
            try
            {
                return !_started || _process.HasExited && Inspect().Active == 0 &&
                    (!_granted || _release!.WaitOne(0) || clear?.Invoke() == true);
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { return false; }
        }

        public void Dispose()
        {
            _process.Dispose();
            _permit?.Dispose();
            _cancel?.Dispose();
            _release?.Dispose();
            _job?.Dispose();
        }

        internal async Task<ProcessResult> RunAsync(ProcessStartInfo start, Func<string, bool> consume,
            Action<string> reject, CancellationToken token)
        {
            var retained = false;
            try
            {
                token.ThrowIfCancellationRequested();
                _cancel = Unique("Cancel");
                _permit = Unique("Permit");
                _release = Unique("Release");
                _job = CreateJobObjectW(0, _name + "Scope");
                if (_job.IsInvalid || Marshal.GetLastPInvokeError() == 183) throw ResourceStopped();
                _process.StartInfo = start;
                _process.OutputDataReceived += (_, e) =>
                {
                    if (e.Data is { } line && !consume(line)) reject(line);
                };
                _process.ErrorDataReceived += (_, e) => { if (e.Data != null) reject(e.Data); };
                using var signal = token.Register(() => _cancel.Set());
                token.ThrowIfCancellationRequested();
                CheckGameDay();
                _started = _process.Start();
                if (!_started) throw ResourceStopped();
                trace?.At(ResourceStage.Permit);
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
                var handshake = Environment.TickCount64 + 15000;
                while (!_process.HasExited)
                {
                    token.ThrowIfCancellationRequested();
                    CheckGameDay();
                    var count = Inspect();
                    if (count.Total > 1 || count.Active > 1) throw ResourceStopped();
                    if (!_granted)
                    {
                        if (Environment.TickCount64 >= handshake || _release.WaitOne(0)) throw ResourceStopped();
                        if (count.Active == 1)
                        {
                            token.ThrowIfCancellationRequested();
                            CheckGameDay();
                            _granted = true;
                            if (_permit.Set()) trace?.At(ResourceStage.Receipt);
                        }
                    }
                    await Task.Delay(30, token).ConfigureAwait(false);
                }
                if (trace != null)
                {
                    try { trace.Exited(_process.ExitCode); }
                    catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                }
                if (!await _process.DrainOutputAndCancelAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false) ||
                    !_granted || !SafeToRelease()) throw ResourceStopped();
                token.ThrowIfCancellationRequested();
                return new ProcessResult(_process.ExitCode, "", "");
            }
            catch
            {
                if (_started)
                {
                    _cancel!.Set();
                    var end = Environment.TickCount64 + 3000;
                    while (!SafeToRelease() && Environment.TickCount64 < end)
                        await Task.Delay(40).ConfigureAwait(false);
                    if (!SafeToRelease())
                    {
                        retained = true;
                        gate.Retain(this);
                        throw Unreleased();
                    }
                }
                throw;
            }
            finally { if (!retained) Dispose(); }
        }
    }
}
