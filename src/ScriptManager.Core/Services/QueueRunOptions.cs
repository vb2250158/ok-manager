using System.Globalization;

namespace ScriptManager.Core.Services;

/// <summary>Applies to one explicit --run-queue invocation only.</summary>
public sealed record QueueRunOptions(int? SkipIfRan = null, bool SkipIfDone = false)
{
    public bool Filtered => SkipIfRan.HasValue || SkipIfDone;

    public static bool TryParse(IReadOnlyList<string> args, out QueueRunOptions? request)
    {
        request = null;
        if (!args.Any(a => a.Equals("--run-queue", StringComparison.OrdinalIgnoreCase) ||
                           a.StartsWith("--skip-if-", StringComparison.OrdinalIgnoreCase)))
            return true; // Normal UI launch or a different command.

        var run = false;
        int? count = null;
        var done = false;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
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
        request = new(count, done);
        return true;
    }
}
