using System.Globalization;

namespace ScriptManager.Core.Services;

/// <summary>Applies to one explicit queue or project-list invocation only.</summary>
public sealed record QueueRunOptions(int? SkipIfRan = null, bool SkipIfDone = false)
{
    // Canonical, immutable and ordered. Only the parser can construct a scoped command.
    public string? ProjectIds { get; private init; }
    public bool Filtered => SkipIfRan.HasValue || SkipIfDone;

    public static bool TryParse(IReadOnlyList<string> args, out QueueRunOptions? request)
    {
        request = null;
        if (!args.Any(a => a.Equals("--run-queue", StringComparison.OrdinalIgnoreCase) ||
                           a.StartsWith("--run-project", StringComparison.OrdinalIgnoreCase) ||
                           a.StartsWith("--skip-if-", StringComparison.OrdinalIgnoreCase)))
            return true; // Normal UI launch or a different command.

        string? projects = null;
        var run = false;
        int? count = null;
        var done = false;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--run-projects" when !run:
                    // A separate verb is essential: old versions start the entire queue if they
                    // see --run-queue anywhere, even when they do not understand other arguments.
                    if (++i >= args.Count) return false;
                    var ids = args[i].Split(',');
                    if (ids.Any(id => !OfficialLauncher.Supports(id)) ||
                        ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Length) return false;
                    projects = args[i].ToLowerInvariant();
                    run = true;
                    break;
                case "--run-queue" when !run:
                    run = true;
                    break;
                case "--skip-if-done" when !done:
                    done = true;
                    break;
                case "--skip-if-ran" when count is null:
                    if (++i >= args.Count ||
                        !int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                        value < 1) return false;
                    count = value;
                    break;
                default:
                    return false; // Never turn an invalid filter into an unfiltered run.
            }
        }
        if (!run) return false;
        request = new(count, done) { ProjectIds = projects };
        return true;
    }
}
