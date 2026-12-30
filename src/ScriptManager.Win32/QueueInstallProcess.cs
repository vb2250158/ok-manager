using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ScriptManager.Core.Services;

namespace ScriptManager.Win32;

/// <summary>Unattended Git, venv and pip. Measure the entire job, including silent downloads by a child.</summary>
public sealed class QueueInstallProcess(TimeProvider? clock = null) : IQueueInstallProcess
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private bool ExternalTimeout { get; init; }
    private int? LimitMinutes { get; init; }
    private long Started { get; init; }

    // One budget spans all commands of this installation. A fetch or recovery already has its own timeout.
    public IQueueInstallProcess ForInstallation(int? timeoutMinutes) => new QueueInstallProcess(_clock)
    {
        LimitMinutes = timeoutMinutes is > 0 ? timeoutMinutes : null,
        Started = _clock.GetTimestamp()
    };

    public IQueueInstallProcess ForExternalTimeout() => new QueueInstallProcess(_clock) { ExternalTimeout = true };

    private void CheckBudget(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (LimitMinutes is { } limit && _clock.GetElapsedTime(Started) >= TimeSpan.FromMinutes(limit))
            throw new QueueInstallStalledException(limit);
    }

    public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<string>? onLine, CancellationToken stop)
    {
        CheckBudget(stop);
        using var job = new JobObject();
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable, 65536);
        using var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable, 65536);
        using var process = job.StartInstaller(start, output, error);
        try
        {
            // A single ready buffer can hold thousands of synchronous log callbacks.
            Action<string>? notify = onLine is null ? null : line =>
            {
                CheckBudget(stop);
                onLine(line);
            };
            var stdout = new Output(output, notify);
            var stderr = new Output(error, notify);
            var progress = _clock.GetTimestamp();
            ulong bytes = 0;
            long userTime = 0;
            while (true)
            {
                CheckBudget(stop);
                var sample = job.Activity;
                // A helper may outlive its parent or close its pipes early. Conversely, an unrelated
                // process may hold an inherited pipe handle. Trust the job, not the root process or EOF.
                var drained = stdout.Drain() & stderr.Drain();
                if (sample.Active == 0 && drained) break;
                if (!ExternalTimeout)
                {
                    var repeats = stdout.RepeatedBytes + stderr.RepeatedBytes;
                    var transferred = sample.Bytes - Math.Min(sample.Bytes, repeats);
                    if (transferred > bytes || sample.UserTime > userTime)
                    {
                        bytes = Math.Max(bytes, transferred);
                        userTime = sample.UserTime;
                        progress = _clock.GetTimestamp();
                    }
                    else if (_clock.GetElapsedTime(progress) >= InstallerService.QueueNetworkTimeout)
                        throw new QueueInstallStalledException();
                }
                await Task.Delay(20, stop).ConfigureAwait(false);
            }
            if (!GetExitCodeProcess(process, out int code)) throw new Win32Exception();
            var result = new ProcessResult(code, stdout.Finish(), stderr.Finish());
            CheckBudget(stop);
            return result;
        }
        catch
        {
            // Do not release the checkout or start rollback while a writer is still alive.
            try
            {
                job.Terminate();
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (job.ActiveProcessCount > 0)
                    await Task.Delay(20, cleanup.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new QueueInstallExitUnconfirmedException(ex);
            }
            stop.ThrowIfCancellationRequested();
            throw;
        }
    }

    // Read at most one buffer from each stream per poll, even under continuous output.
    // Keep incomplete UTF-8 sequences as bytes until the next delimiter or the final drain.
    private sealed class Output(AnonymousPipeServerStream pipe, Action<string>? onLine)
    {
        private readonly MemoryStream _data = new();
        private int _line;
        private string? _previous;
        private bool _repeated;
        public ulong RepeatedBytes { get; private set; }

        public bool Drain()
        {
            if (!PeekNamedPipe(pipe.SafePipeHandle, 0, 0, 0, out uint available, 0))
            {
                if (Marshal.GetLastWin32Error() == 109) return true; // ERROR_BROKEN_PIPE
                throw new Win32Exception();
            }
            if (available == 0) return true;
            var offset = (int)_data.Length;
            int count = (int)Math.Min(available, 65536);
            _data.SetLength(offset + count);
            var data = _data.GetBuffer();
            int n = pipe.Read(data, offset, count);
            _data.SetLength(offset + n);
            for (int i = offset; i < offset + n; i++)
            {
                if (data[i] is not (10 or 13)) continue;
                if (data[i] == 10 && i > 0 && data[i - 1] == 13)
                {
                    if (_repeated) RepeatedBytes++;
                }
                else
                {
                    var line = Encoding.UTF8.GetString(data, _line, i - _line);
                    if (_line == 0) line = line.TrimStart('\uFEFF');
                    _repeated = line == _previous;
                    if (_repeated) RepeatedBytes += (ulong)(i - _line + 1);
                    _previous = line;
                    onLine?.Invoke(line);
                }
                _line = i + 1;
            }
            return n == available;
        }

        public string Finish()
        {
            var data = _data.GetBuffer();
            var length = (int)_data.Length;
            if (_line < length) onLine?.Invoke(Encoding.UTF8.GetString(data, _line, length - _line));
            return Encoding.UTF8.GetString(data, 0, length).TrimStart('\uFEFF').ReplaceLineEndings().TrimEnd();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PeekNamedPipe(SafePipeHandle pipe, nint buffer, uint size, nint read,
        out uint available, nint left);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);
}

public sealed partial class JobObject
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public JOBOBJECT_BASIC_ACCOUNTING_INFORMATION Basic;
        public IO_COUNTERS Io;
    }

    internal unsafe (uint Active, ulong Bytes, long UserTime) Activity
    {
        get
        {
            const int JobObjectBasicAndIoAccountingInformation = 8;
            Accounting info;
            if (!QueryInformationJobObjectRaw(_handle, JobObjectBasicAndIoAccountingInformation,
                    (nint)(&info), (uint)sizeof(Accounting), 0))
                throw new Win32Exception();
            return (info.Basic.ActiveProcesses, info.Io.ReadTransferCount + info.Io.WriteTransferCount,
                info.Basic.TotalUserTime);
        }
    }

    // Process.Start followed by AssignProcess loses descendants created before assignment.
    // Assign on creation and inherit only the three pipe handles. No shell or temporary files.
    internal unsafe SafeProcessHandle StartInstaller(ProcessStartInfo start, AnonymousPipeServerStream output,
        AnonymousPipeServerStream error)
    {
        const int HandleList = 0x20002, JobList = 0x2000d;
        const uint CreateNoWindow = 0x08000000, UnicodeEnvironment = 0x400, ExtendedStartup = 0x80000;
        var command = new StringBuilder(Quote(start.FileName));
        foreach (var arg in start.ArgumentList) command.Append(' ').Append(Quote(arg));
        var environment = string.Join('\0', start.Environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
            .Select(e => $"{e.Key}={e.Value}")) + "\0\0";
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        // Only the child must retain the client ends, even if CreateProcess fails.
        using var stdin = input.ClientSafePipeHandle;
        using var stdout = output.ClientSafePipeHandle;
        using var stderr = error.ClientSafePipeHandle;
        nint* handles = stackalloc nint[3]
        {
            stdin.DangerousGetHandle(), stdout.DangerousGetHandle(), stderr.DangerousGetHandle()
        };
        nint job = _handle;
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref size);
        if (size == 0) throw new Win32Exception();
        var list = Marshal.AllocHGlobal((nint)size);
        try
        {
            if (!InitializeProcThreadAttributeList(list, 2, 0, ref size)) throw new Win32Exception();
            try
            {
                var startup = new StartupInfo
                {
                    Size = sizeof(StartupInfo), Flags = 0x100, Input = handles[0], Output = handles[1],
                    Error = handles[2], Attributes = list
                };
                if (!UpdateProcThreadAttribute(list, 0, HandleList, handles, 3 * (nuint)IntPtr.Size, 0, 0)
                    || !UpdateProcThreadAttribute(list, 0, JobList, &job, (nuint)IntPtr.Size, 0, 0))
                    throw new Win32Exception();
                fixed (char* env = environment)
                {
                    if (!CreateProcessW(0, command, 0, 0, true, CreateNoWindow | UnicodeEnvironment | ExtendedStartup,
                            env, start.WorkingDirectory, ref startup, out var info))
                        throw new InvalidOperationException($"无法启动「{start.FileName}」", new Win32Exception());
                    CloseHandle(info.Thread);
                    return new SafeProcessHandle(info.Process, true);
                }
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally { Marshal.FreeHGlobal(list); }
    }

    // Windows argv quoting: double backslashes only before a literal or closing quote.
    private static string Quote(string value)
    {
        if (value.Contains('\0')) throw new ArgumentException(nameof(value));
        var text = new StringBuilder("\"");
        var slashes = 0;
        foreach (char ch in value)
        {
            if (ch == '\\') { slashes++; continue; }
            text.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch);
            slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedBytes;
        public nint Reserved2, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool UpdateProcThreadAttribute(nint list, int flags, nuint attribute, void* value,
        nuint size, nint previous, nint returned);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern unsafe bool CreateProcessW(nint name, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inherit, uint flags, char* environment, string directory, ref StartupInfo startup,
        out ProcessInfo process);
}
