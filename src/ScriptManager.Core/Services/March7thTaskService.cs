using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScriptManager.Core.Services;

public sealed record March7thTask(string Id, string Name);
public sealed record March7thAccount(string Uid, string Name, bool Rotate);
public sealed record March7thAccountStatus(bool Enabled, bool Effective, IReadOnlyList<March7thAccount> Accounts);

public static partial class March7thTaskService
{
    public const string DefaultId = "main";

    // Task IDs become positional arguments. Never accept switches or command fragments.
    [GeneratedRegex(@"\A[a-zA-Z0-9_][a-zA-Z0-9_-]*\z")]
    private static partial Regex TaskIdRegex();

    public static bool IsTaskId(string? id) => id is not null && TaskIdRegex().IsMatch(id);

    public static IReadOnlyList<March7thTask> ParseTasks(string output)
    {
        var tasks = new List<March7thTask>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(output);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object ||
                    !row.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                    !row.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
                    continue;

                var taskId = id.GetString()!;
                var label = name.GetString()!.Trim();
                if (IsTaskId(taskId) && label.Length > 0 && seen.Add(taskId))
                    tasks.Add(new March7thTask(taskId, label));
            }
        }
        // JsonDocument accepts escaped lone surrogates until GetString decodes them.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return [];
        }
        return tasks;
    }

    public static March7thAccountStatus? ParseAccounts(string output)
    {
        try
        {
            using var doc = JsonDocument.Parse(output);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Object ||
                Flag(accounts, "unavailable") ||
                !accounts.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
                return null;

            var rows = new List<March7thAccount>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in list.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("uid", out var uid)) continue;
                var id = uid.ToString();
                if (!March7thQueueArguments.IsUid(id) || !seen.Add(id)) continue;
                var name = row.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String
                    ? label.GetString()!.Trim() : "";
                rows.Add(new(id, name, Flag(row, "rotate")));
            }
            return new(Flag(accounts, "enabled"), Flag(accounts, "effective"), rows);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }

        static bool Flag(JsonElement row, string key) =>
            row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    }

    public static async Task<IReadOnlyList<March7thTask>> LoadAsync(string installDirectory) =>
        await QueryAsync(installDirectory, ["--list", "--json"]).ConfigureAwait(false) is { } json ? ParseTasks(json) : [];

    public static async Task<March7thAccountStatus?> LoadAccountsAsync(string installDirectory) =>
        await QueryAsync(installDirectory, ["--status"]).ConfigureAwait(false) is { } json ? ParseAccounts(json) : null;

    private static async Task<string?> QueryAsync(string installDirectory, string[] arguments)
    {
        var cli = Path.Combine(installDirectory, "m7a.exe");
        if (!File.Exists(cli)) return null;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var result = await ProcessRunner.RunAsync(cli, arguments, installDirectory,
                cancellationToken: timeout.Token).ConfigureAwait(false);
            return result.ExitCode == 0 ? result.StdOut : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
