using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace ScriptManager.Win32;

public sealed record LogonTask(string Path, bool Enabled);

/// <summary>Reads and switches scheduled tasks by full path.</summary>
public interface ILogonTaskStore
{
    /// <summary>Null when the task does not exist.</summary>
    bool? IsEnabled(string path);
    void SetEnabled(string path, bool enabled);
}

/// <summary>
/// Scheduled tasks that Windows starts again when a child session logs on. Only third-party tasks that run
/// as the current user are offered; SYSTEM, Windows and OK-Manager's own tasks are never touched.
/// </summary>
public sealed class LogonTaskService : ILogonTaskStore
{
    private const int IncludeHidden = 1;
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public IReadOnlyList<LogonTask> ListUserLogonTasks()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } user) return [];

        var result = new List<LogonTask>();
        Collect(Connect().GetFolder("\\"), user, result);
        return result.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Collect(dynamic folder, SecurityIdentifier user, List<LogonTask> result)
    {
        foreach (dynamic task in folder.GetTasks(IncludeHidden))
        {
            try
            {
                string path = task.Path;
                if (IsEligible(path, (string)task.Xml, user))
                    result.Add(new LogonTask(path, (bool)task.Enabled));
            }
            catch
            {
                // Skip tasks that cannot be read.
            }
        }

        foreach (dynamic child in folder.GetFolders(0))
        {
            try
            {
                if (!IsExcludedPath((string)child.Path + "\\"))
                    Collect(child, user, result);
            }
            catch
            {
                // Skip folders that cannot be read.
            }
        }
    }

    public static bool IsEligible(string path, string xml, SecurityIdentifier user)
    {
        if (IsExcludedPath(path)) return false;

        var root = XDocument.Parse(xml).Root;
        var principals = root?.Element(Ns + "Principals")?.Elements(Ns + "Principal").ToList();
        if (principals is not { Count: 1 } || !IsUser((string?)principals[0].Element(Ns + "UserId"), user))
            return false;

        return root!.Element(Ns + "Triggers")?.Elements().Any(t =>
            (t.Name == Ns + "LogonTrigger" || t.Name == Ns + "SessionStateChangeTrigger") &&
            !string.Equals(((string?)t.Element(Ns + "Enabled"))?.Trim(), "false", StringComparison.OrdinalIgnoreCase)) == true;
    }

    private static bool IsExcludedPath(string path)
        => path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
           path.Equals("\\" + WindowsStartupService.TaskName, StringComparison.OrdinalIgnoreCase) ||
           path.Equals("\\" + WakeTaskService.TaskName, StringComparison.OrdinalIgnoreCase) ||
           path.StartsWith(@"\OKManager_ChildAgent_", StringComparison.OrdinalIgnoreCase);

    private static bool IsUser(string? userId, SecurityIdentifier user)
    {
        if (string.IsNullOrWhiteSpace(userId)) return false;
        if (string.Equals(userId, user.Value, StringComparison.OrdinalIgnoreCase)) return true;
        if (userId.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            return new NTAccount(userId).Translate(typeof(SecurityIdentifier)).Equals(user);
        }
        catch
        {
            return false;
        }
    }

    public bool? IsEnabled(string path)
    {
        var task = Find(path);
        return task is null ? null : (bool)task.Enabled;
    }

    public void SetEnabled(string path, bool enabled)
    {
        var task = Find(path) ?? throw new FileNotFoundException("Scheduled task not found.", path);
        task.Enabled = enabled;
    }

    internal static (int State, int Result)? ReadRunStatus(string path)
    {
        var task = Find(path);
        if (task is null) return null;
        return ((int)task.State, (int)task.LastTaskResult);
    }

    private static dynamic? Find(string path)
    {
        try
        {
            return Connect().GetFolder("\\").GetTask(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException ||
                                   ex is COMException { HResult: unchecked((int)0x80070002) or unchecked((int)0x80070003) })
        {
            return null;
        }
    }

    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service;
    }
}
