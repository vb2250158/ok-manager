using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // A versioned AP launcher removes its previous directory on update. Never
    // edit the local binding or use a directory listing as a launch authority.
    internal sealed record ApInstallation(string Image, Version Version)
    {
        internal const string Publisher = "上海蛮奈网络科技有限公司";
        internal sealed record Entry(string Name, string Location, string Icon, string Version);
        private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

        internal static bool Eligible(OfficialLauncherProfile profile) =>
            profile is { UiLauncherPath: null, UiLauncherSha256: null, RecoverStaleApLauncher: false,
                StartButton: "启动游戏" } && Shape(profile.LauncherPath) != null;

        internal static ApInstallation? Shape(string path)
        {
            if (!Path.IsPathFullyQualified(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
                path[1..3] != @":\" || path.AsSpan(3).Contains(':') || path.Contains('/') ||
                path.Split('\\').Any(part => part.EndsWith('.') || part.EndsWith(' ')) ||
                !Same(path, Path.GetFullPath(path)) || !Same(Path.GetFileName(path), "launcher.exe"))
                return null;
            var folder = Path.GetFileName(Path.GetDirectoryName(path));
            return Version.TryParse(folder, out var version) && version.Revision >= 0 &&
                version.ToString() == folder && Directory.GetParent(path)?.Parent?.Parent != null
                ? new(path, version) : null;
        }

        private string Root => Path.GetDirectoryName(Path.GetDirectoryName(Image))!;

        // Read only uninstall metadata. Never evaluate command lines or expand
        // environment variables. An icon index is not an executable argument.
        internal static ApInstallation Select(string previous, IEnumerable<Entry> entries)
        {
            var old = Shape(previous) ?? throw Invalid("AP_Registration");
            ApInstallation? selected = null;
            foreach (var row in entries)
            {
                if (!Regex.IsMatch(row.Name, @"\A(?:蓝色星原(?:[：:]旅谣)?|Azur ?Promilia)(?: ?(?:启动器|Launcher))?\z",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                var location = row.Location.Trim().Trim('"').TrimEnd('\\');
                var icon = Regex.Replace(row.Icon.Trim(), @",\s*-?[0-9]+\z", "").Trim().Trim('"');
                var target = Shape(icon);
                if (target == null && icon.Length == 0 && location.Length > 0)
                    target = Shape(Path.Combine(location, "launcher.exe"));
                if (target == null || !Same(target.Root, old.Root))
                {
                    if (Same(location, old.Root) || Same(Path.GetDirectoryName(location) ?? "", old.Root) ||
                        icon.StartsWith(old.Root + @"\", StringComparison.OrdinalIgnoreCase))
                        throw Invalid("AP_Registration");
                    continue;
                }
                if ((location.Length > 0 && !Same(location, old.Root) &&
                    !Same(location, Path.GetDirectoryName(target.Image)!)) ||
                    (row.Version.Length > 0 && row.Version != target.Version.ToString()))
                    throw Invalid("AP_Conflict");
                if (selected != null && !Same(selected.Image, target.Image))
                    throw new InvalidOperationException(Loc.Format("AP_MultipleFmt", selected.Version, target.Version));
                selected = target;
            }
            if (selected == null) throw Invalid("AP_Registration");
            if (selected.Version <= old.Version) throw Invalid("AP_Conflict");
            return selected;
        }

        private static IEnumerable<Entry> Registered(CancellationToken token)
        {
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var list = root.OpenSubKey(Uninstall);
                if (list == null) continue;
                foreach (var name in list.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    using var item = list.OpenSubKey(name);
                    string Read(string key) => item?.GetValue(key, null,
                        RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                    var title = Read("DisplayName");
                    if (title.StartsWith("蓝色星原", StringComparison.Ordinal) ||
                        title.StartsWith("Azur", StringComparison.OrdinalIgnoreCase))
                        yield return new(title, Read("InstallLocation"), Read("DisplayIcon"), Read("DisplayVersion"));
                }
            }
        }

        internal static ApInstallation Resolve(string previous, CancellationToken token)
        {
            // File.Exists alone also returns false for access denied. A link at
            // the old version directory cannot authorize changing the binding.
            token.ThrowIfCancellationRequested();
            try
            {
                if (File.GetAttributes(Path.GetDirectoryName(previous)!).HasFlag(FileAttributes.ReparsePoint))
                    throw Invalid("AP_Conflict");
                File.GetAttributes(previous);
                throw Invalid("AP_Conflict");
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { }
            return Select(previous, Registered(token));
        }

        internal static bool Identity(Version folder, Version file, string? cn, string? organization) =>
            folder == file && cn == Publisher && organization == Publisher;

        internal FileStream Pin(string? digest)
        {
            var file = new FileInfo(Image);
            for (var dir = file.Directory; dir != null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Invalid("AP_Signature");
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Invalid("AP_Signature");
            var stream = File.OpenRead(Image);
            try
            {
                // Same handle-based, offline Authenticode policy as stale-launcher recovery.
                var leaf = SilverSigner(stream) ?? throw Invalid("AP_Signature");
                using var cert = X509CertificateLoader.LoadCertificate(leaf);
                var company = cert.SubjectName.EnumerateRelativeDistinguishedNames().Where(rdn =>
                    !rdn.HasMultipleElements && rdn.GetSingleElementType().Value == "2.5.4.10")
                    .Select(rdn => rdn.GetSingleElementValue()).Take(2).ToArray();
                var v = FileVersionInfo.GetVersionInfo(Image);
                if (company.Length != 1 || !Identity(Version, new(v.FileMajorPart, v.FileMinorPart,
                    v.FileBuildPart, v.FilePrivatePart), cert.GetNameInfo(X509NameType.SimpleName, false), company[0]) ||
                    digest != null && !Same(Digest(stream), digest))
                    throw Invalid("AP_Signature");
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        internal static string Digest(FileStream stream)
        {
            stream.Position = 0;
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        internal static InvalidOperationException Invalid(string key) => new(Loc.Get(key));
    }
}
