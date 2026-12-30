using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed partial class GitCheckoutService
{
    // A failed pip invocation alone is not evidence of damage. Only follow ordinary direct pins.
    // Ignore environment markers, extras, hashes, URLs and ambiguous line continuations.
    [GeneratedRegex(@"^([A-Za-z0-9]+(?:[._-][A-Za-z0-9]+)*)[ \t]*==[ \t]*([0-9]+(?:\.[0-9]+)*)$")]
    private static partial Regex SimplePin();

    // Only unqualified numeric release pins are tracked. For a public == pin, PEP 440
    // ignores the installed local label and compares numeric segments with zero padding.
    [GeneratedRegex(@"\A([0-9]+(?:\.[0-9]+)*)(?:\+[A-Za-z0-9]+(?:[._-][A-Za-z0-9]+)*)?\z")]
    private static partial Regex InstalledRelease();

    internal sealed class PinnedPackages
    {
        private readonly Dictionary<string, (string Metadata, string Required)> _pins = new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _removed =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly string _site;

        public PinnedPackages(string python, PyAppifyProfile profile, string? contents)
        {
            _site = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(python)!, "..", "Lib", "site-packages"));
            if (!profile.Requirements.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(contents) || contents.Contains('\\')) return;
            foreach (var raw in contents.Split('\n'))
            {
                var pin = SimplePin().Match(raw.Trim());
                if (!pin.Success) continue;
                var key = Key(pin.Groups[1].Value, pin.Groups[2].Value);
                if (FindInstalled(key) is { } actual) _pins[actual.Key] = (actual.Metadata, key);
                else Complete = false;
            }
        }

        private static string Key(string name, string version) => name.Replace('-', '_').Replace('.', '_') + "-" + version;

        private static bool MatchesMetadata(string file, string key)
        {
            try
            {
                string? name = null, version = null;
                foreach (var line in File.ReadLines(file))
                {
                    if (line.Length == 0) break;
                    if (line.StartsWith("Name:", StringComparison.OrdinalIgnoreCase)) name = line[5..].Trim();
                    if (line.StartsWith("Version:", StringComparison.OrdinalIgnoreCase)) version = line[8..].Trim();
                    if (name is not null && version is not null)
                        return string.Equals(Key(name, version), key, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return false;
        }

        private (string Key, string Metadata)? FindInstalled(string key)
        {
            var exact = Path.Combine(_site, key + ".dist-info", "METADATA");
            if (MatchesMetadata(exact, key)) return (key, exact);
            var separator = key.LastIndexOf('-');
            var prefix = key[..(separator + 1)];
            var expected = Release(key[(separator + 1)..]);
            try
            {
                foreach (var folder in Directory.EnumerateDirectories(_site, prefix + "*.dist-info"))
                {
                    var stem = Path.GetFileNameWithoutExtension(folder);
                    if (!stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var match = InstalledRelease().Match(stem[prefix.Length..]);
                    if (!match.Success || Release(match.Groups[1].Value) != expected) continue;
                    var file = Path.Combine(folder, "METADATA");
                    if (MatchesMetadata(file, stem)) return (stem, file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return null;

            // Keep internal zero components. Do not parse a version as a fixed-width System.Version.
            static string Release(string value) => string.Join('.', value.Split('.').Select(part => part.TrimStart('0'))).TrimEnd('.');
        }

        // The pip receipt names what was installed. Verify the original requirement again
        // after a recorded removal, including when the installed spelling differed.
        public bool Complete { get; } = true;

        public void Observe(string line)
        {
            const string prefix = "Successfully uninstalled ";
            line = line.Trim();
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) return;
            var split = line.LastIndexOf('-');
            if (split <= prefix.Length) return;
            var key = Key(line[prefix.Length..split], line[(split + 1)..]);
            if (_pins.ContainsKey(key)) _removed.TryAdd(key, true);
        }

        public bool LostPin()
        {
            foreach (var key in _removed.Keys)
            {
                try { _ = File.GetAttributes(_pins[key].Metadata); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    if (FindInstalled(_pins[key].Required) is null) return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return false;
        }
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Revision(string? branch, string commit) => Digest($"{branch}\0{commit}");

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId { public ulong Volume, Low, High; }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int info,
        out FileId result, uint size);

    // A replacement clone at the same path is a different installation. Do not persist a path or remote.
    public static string? SourceId(string path)
    {
        if (DirectoryKey(path) is not { } key) return null;
        try
        {
            using var handle = CreateFile(Path.Combine(key, ".git"), 0, FileShare.ReadWrite | FileShare.Delete,
                0, FileMode.Open, 0x02000000, 0);
            const int fileIdInfo = 18;
            if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, fileIdInfo, out var id,
                    (uint)Marshal.SizeOf<FileId>())) return null;
            return Digest($"{key.ToUpperInvariant()}\0{id.Volume:X16}{id.High:X16}{id.Low:X16}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task<string> RevisionAsync(string folder, CancellationToken ct) =>
        Revision(await CurrentBranchAsync(folder, ct).ConfigureAwait(false),
            await CommitAsync(folder, "HEAD", ct).ConfigureAwait(false));

    private async Task<GitRepair?> DescribeFailureAsync(string checkout, string? source, string? branch,
        string previous, string target, bool interrupted, PyAppifyProfile oldProfile, string? oldRequirements,
        bool submodules, bool dependencies, bool environmentTouched, bool restored)
    {
        if (source is null || target == previous || !(interrupted || submodules || dependencies)) return null;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var expected = Revision(branch, restored ? previous : target);
            if (SourceId(checkout) != source ||
                await RevisionAsync(checkout, limit.Token).ConfigureAwait(false) != expected) return null;
            if (interrupted)
            {
                // A hook may stall after HEAD moved. Never use this observation to roll back a ref.
                var status = await GitCheckedAsync(checkout,
                    ["status", "--porcelain", "--untracked-files=no", "--ignore-submodules=all"], limit.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(status)) return null;
                if (File.Exists(Path.Combine(checkout, ".gitmodules")))
                {
                    var links = await ModulePathsAsync(checkout, previous, target, limit.Token).ConfigureAwait(false);
                    submodules = (await SubmodulesAsync(checkout, limit.Token, links.Changed).ConfigureAwait(false)).Any(row => row[0] != ' ');
                }
            }
            if (interrupted || submodules)
            {
                var profile = ReadProfile(checkout);
                dependencies = FindVenvPython(checkout) is null ||
                    (!string.IsNullOrWhiteSpace(profile.Requirements) &&
                     (profile.Requirements != oldProfile.Requirements || profile.PipArgs != oldProfile.PipArgs ||
                      ReadRequirementsContent(checkout, profile) != oldRequirements));
            }
            if (!(submodules || dependencies)) return null;
            if (interrupted && (SourceId(checkout) != source ||
                await RevisionAsync(checkout, limit.Token).ConfigureAwait(false) != expected)) return null;
            return new GitRepair(source, Revision(branch, previous), Revision(branch, target),
                submodules, dependencies, environmentTouched) { ModuleUpdateStarted = submodules && !interrupted };
        }
        catch (Exception ex) when (ex is not QueueInstallExitUnconfirmedException)
        {
            System.Diagnostics.Trace.TraceWarning("Cannot verify checkout after failure ({0}).", ex.GetType().Name);
            return null;
        }
    }

    // A bare --init can re-enable a named module with active=false. Preserve any existing
    // filter and let Git apply its own rules, including on a checkout with no selection.
    private async Task UpdateSubmodulesAsync(string folder, CancellationToken ct)
    {
        var rules = await GitAsync(folder,
            ["config", "-z", "--name-only", "--get-regexp", @"^submodule\.(active|.*\.(active|update))$"], ct).ConfigureAwait(false);
        if (rules.ExitCode is not (0 or 1)) throw new InvalidOperationException(Loc.Get("Git_RepairModules"));
        var namedOnly = rules.ExitCode == 0 &&
            !rules.StdOut.Split('\0').Contains("submodule.active", StringComparer.OrdinalIgnoreCase);
        await GitCheckedAsync(folder, namedOnly
            ? ["-c", "submodule.active=.", "submodule", "update", "--init", "--recursive"]
            : ["submodule", "update", "--init", "--recursive"], ct).ConfigureAwait(false);
    }

    // Recover new paths from Git itself, never from saved command arguments or a mutable
    // reflog entry alone. Loss of the old ref means we cannot safely initialize new modules.
    private async Task<(string[]? Changed, string[] Added)> PendingModulesAsync(string folder, GitRepair pending, CancellationToken ct)
    {
        var branch = await CurrentBranchAsync(folder, ct).ConfigureAwait(false);
        var head = await CommitAsync(folder, "HEAD", ct).ConfigureAwait(false);
        if (Revision(branch, head) != pending.Applied) return (null, []);
        foreach (var hint in new[] { "ORIG_HEAD", "HEAD@{1}", "HEAD^" })
        {
            var prior = await GitAsync(folder, ["rev-parse", "--verify", "--quiet", hint + "^{commit}"], ct).ConfigureAwait(false);
            if (prior.ExitCode != 0 || Revision(branch, prior.StdOut.Trim()) != pending.Previous) continue;
            return await ModulePathsAsync(folder, prior.StdOut.Trim(), head, ct, pending.ModuleUpdateStarted).ConfigureAwait(false);
        }
        return (null, []);
    }

    private async Task<(string[] Changed, string[] Added)> ModulePathsAsync(
        string folder, string before, string after, CancellationToken ct, bool includeActive = false)
    {
        async Task<(string Key, string Value)[]> Config(params string[] args)
        {
            var result = await GitAsync(folder, ["config", "-z", .. args], ct).ConfigureAwait(false);
            if (result.ExitCode == 1) return [];
            if (result.ExitCode != 0) throw new InvalidOperationException(Loc.Get("Git_RepairModules"));
            return result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(field =>
            {
                // ProcessRunner and QueueInstallProcess both normalize the key separator to CRLF.
                var keyEnd = field.IndexOf('\n');
                return keyEnd < 0 ? (field, "") : (field[..keyEnd].TrimEnd('\r'), field[(keyEnd + 1)..]);
            }).ToArray();
        }

        var diff = await GitCheckedAsync(folder,
            ["diff", "--raw", "-z", "--no-renames", "--no-ext-diff", "--ignore-submodules=none",
             "--diff-filter=AMT", before, after, "--"], ct).ConfigureAwait(false);
        var fields = diff.Split('\0');
        var changed = new Dictionary<string, bool>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < fields.Length; i += 2)
            if (fields[i].Split(' ') is [_, "160000", _, _, var status]) changed[fields[i + 1]] = status == "A";
        if (!includeActive && changed.Count == 0) return ([], []);

        // A failed update can involve an already active checkout even if its gitlink
        // did not move. An interrupted hook has not attempted that update yet.
        var candidates = changed.Keys.ToHashSet(StringComparer.Ordinal);
        if (includeActive)
        {
            var tree = await GitCheckedAsync(folder, ["ls-tree", "-rz", "--full-tree", after], ct).ConfigureAwait(false);
            foreach (var row in tree.Split('\0'))
                if (row.StartsWith("160000 ", StringComparison.Ordinal)) candidates.Add(row[(row.IndexOf('\t') + 1)..]);
        }
        if (candidates.Count == 0) return ([], []);
        // A module's config name need not match its checkout path. Ask Git to interpret
        // booleans and pathspecs, including multiple positive selectors and exclusions.
        var declarations = await Config("--file", ".gitmodules", "--get-regexp", @"^submodule\..*\.(path|update)$").ConfigureAwait(false);
        var names = declarations.Where(p => p.Key.EndsWith(".path", StringComparison.Ordinal))
            .ToDictionary(p => p.Value, p => p.Key[..^5], StringComparer.Ordinal);
        var settings = await Config("--get-regexp", @"^submodule\.(active|.*\.update)$").ConfigureAwait(false);
        var flags = await Config("--bool", "--get-regexp", @"^submodule\..*\.active$").ConfigureAwait(false);
        var selectors = settings.Where(p => p.Key == "submodule.active").Select(p => p.Value).ToArray();
        var selected = selectors.Length == 0 ? null :
            (await GitCheckedAsync(folder, ["ls-files", "-z", "--", .. selectors], ct).ConfigureAwait(false))
                .Split('\0').ToHashSet(StringComparer.Ordinal);
        var configured = includeActive && selected is null
            ? await Config("--name-only", "--get-regexp", @"^submodule\..*\.url$").ConfigureAwait(false) : [];

        bool Included(string path)
        {
            if (!names.TryGetValue(path, out var key)) throw new InvalidOperationException(Loc.Get("Git_RepairModules"));
            var mode = settings.LastOrDefault(p => p.Key == key + ".update").Value
                ?? declarations.LastOrDefault(p => p.Key == key + ".update").Value;
            if (string.Equals(mode, "none", StringComparison.OrdinalIgnoreCase)) return false;
            var active = flags.LastOrDefault(p => p.Key == key + ".active").Value;
            if (active is not null) return active == "true";
            if (selected is not null) return selected.Contains(path);
            return changed.ContainsKey(path) || configured.Any(p => p.Key == key + ".url");
        }

        var paths = candidates.Where(Included).ToArray();
        if (paths.Length > 0)
            await GitCheckedAsync(folder, ["diff", "--cached", "--quiet", "--no-ext-diff", "--ignore-submodules=none",
                after, "--", .. paths.Select(Literal)], ct).ConfigureAwait(false);
        return (paths, paths.Where(path => changed.GetValueOrDefault(path)).ToArray());
    }

    // A global --literal-pathspecs would also disable user-supplied exclusions.
    private static string Literal(string path) => ":(literal)" + path;

    private async Task<string[]> SubmodulesAsync(string checkout, CancellationToken ct, string[]? paths = null)
    {
        if (paths is { Length: 0 } || !File.Exists(Path.Combine(checkout, ".gitmodules"))) return [];
        var text = await GitCheckedAsync(checkout, paths is null
            ? ["submodule", "status", "--recursive"]
            : ["submodule", "status", "--recursive", "--", .. paths.Select(Literal)], ct).ConfigureAwait(false);
        // The first column is a status. GitCli.SplitLines strips the space for a clean submodule.
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }


    /// <summary>Only resume unfinished setup at the verified revision. Never merge or reset during repair.</summary>
    public async Task RepairAsync(ScriptManifest manifest, GitRepair pending, bool manual,
        IProgress<InstallProgressReport>? progress, CancellationToken ct)
    {
        var folder = manifest.InstallDirectory;
        var invalid = new InvalidOperationException(Loc.Get("Git_CheckoutChanged"));
        if (!pending.Valid || manifest.Source.Type != DownloadSourceType.GitCheckout ||
            pending.Source != SourceId(folder) || ManifestService.ValidateGitCheckout(folder) is not null) throw invalid;
        var revision = await RevisionAsync(folder, ct).ConfigureAwait(false);
        var previous = revision == pending.Previous;
        if (!previous && revision != pending.Applied && !manual) throw invalid;
        var modules = pending.Submodules && File.Exists(Path.Combine(folder, ".gitmodules"));
        if (pending.Submodules && revision == pending.Applied && !modules) throw invalid;
        var dependencies = pending.Dependencies && (!previous || pending.EnvironmentTouched);
        if (modules || dependencies)
        {
            var lockPath = await GitCheckedAsync(folder, ["rev-parse", "--git-path", "index.lock"], ct).ConfigureAwait(false);
            if (File.Exists(Path.GetFullPath(lockPath.Trim(), folder)))
                throw new InvalidOperationException(Loc.Get("Git_RepairBusy"));
            // Other tracked or untracked files are the user's. Inspect only inputs to the unfinished steps.
            var targets = new List<string> { "--literal-pathspecs", "status", "--porcelain", "--untracked-files=all", "--", ".gitmodules", PyAppifyYml };
            var profile = ReadProfile(folder);
            if (dependencies)
            {
                targets.Add(DefaultRequirements);
                if (profile.Requirements.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    var requirement = Path.GetFullPath(profile.Requirements, folder);
                    if (!requirement.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)) throw invalid;
                    targets.Add(Path.GetRelativePath(folder, requirement));
                }
                else targets.Add("pyproject.toml");
            }
            if (!string.IsNullOrWhiteSpace(await GitCheckedAsync(folder, targets.ToArray(), ct).ConfigureAwait(false)))
                throw new InvalidOperationException(Loc.Get("Git_RepairInputs"));
            if (pending.Source != SourceId(folder) ||
                revision != await RevisionAsync(folder, ct).ConfigureAwait(false)) throw invalid;
        }
        if (modules)
        {
            var links = await PendingModulesAsync(folder, pending, ct).ConfigureAwait(false);
            var paths = links.Changed;
            var status = await SubmodulesAsync(folder, ct, paths).ConfigureAwait(false);
            // Preserve locally selected revisions and conflicts. Do not reactivate a disabled module.
            if (status.Any(row => row[0] is not (' ' or '-')))
                throw new InvalidOperationException(Loc.Get("Git_RepairModules"));
            if (status.Any(row => row[0] == '-'))
            {
                if (paths is null) throw new InvalidOperationException(Loc.Get("Git_RepairModules"));
                progress?.Report(new InstallProgressReport(Loc.Get("Git_RepairChecking"), 35));
                // Limit the write to the same enabled and incomplete paths we checked. A
                // sibling outside this update may be at a different user-selected HEAD.
                var current = await PendingModulesAsync(folder, pending, ct).ConfigureAwait(false);
                if (current.Changed is null || !paths.SequenceEqual(current.Changed) ||
                    !links.Added.SequenceEqual(current.Added)) throw invalid;
                foreach (var path in paths)
                {
                    var rows = await SubmodulesAsync(folder, ct, [path]).ConfigureAwait(false);
                    if (rows.Length == 0 || rows.Any(row => row[0] is not (' ' or '-')))
                        throw new InvalidOperationException(Loc.Get("Git_RepairModules"));
                    if (rows.All(row => row[0] == ' ')) continue;
                    if (pending.Source != SourceId(folder) ||
                        revision != await RevisionAsync(folder, ct).ConfigureAwait(false)) throw invalid;
                    await GitCheckedAsync(folder, links.Added.Contains(path)
                        ? ["submodule", "update", "--init", "--recursive", "--", Literal(path)]
                        : ["submodule", "update", "--recursive", "--", Literal(path)], ct).ConfigureAwait(false);
                }
            }
            if ((await SubmodulesAsync(folder, ct, paths).ConfigureAwait(false)).Any(row => row[0] != ' '))
                throw new InvalidOperationException(Loc.Get("Git_RepairModules"));
        }
        if (dependencies)
        {
            await SyncDependenciesAsync(manifest, progress, ct).ConfigureAwait(false);
            if (previous && FindVenvPython(folder) is { } python)
            {
                var profile = ReadProfile(folder);
                if (!new PinnedPackages(python, profile, ReadRequirementsContent(folder, profile)).Complete)
                    throw new InvalidOperationException(Loc.Get("Git_CheckDependencies"));
            }
        }
        if (pending.Source != SourceId(folder) || revision != await RevisionAsync(folder, ct).ConfigureAwait(false) ||
            FindVenvPython(folder) is null || ManifestService.ValidateGitCheckout(folder) is not null)
            throw invalid;
    }
}
