using System.Reflection;
using System.Runtime.Loader;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Only the Agent is compiled against the Windows OCR API. Load the static
    // recognizer from this installation, never a user-configurable path or entry point.
    internal static Func<byte[], CancellationToken, bool> LoadWeGameOcr() =>
        LoadLauncherOcr<Func<byte[], CancellationToken, bool>>("IsLaunchPage");

    private static Func<byte[], CancellationToken, System.Drawing.Rectangle?> LoadHoyoOcr() =>
        LoadLauncherOcr<Func<byte[], CancellationToken, System.Drawing.Rectangle?>>("FindHoyoStart");

    private static T LoadLauncherOcr<T>(string method) where T : Delegate
    {
        if (!Environment.Is64BitProcess || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            throw new PlatformNotSupportedException();
        var core = typeof(OfficialLauncher).Assembly;
        var directory = Path.GetDirectoryName(new AppPaths(Path.GetDirectoryName(core.Location)).AgentExecutablePath)!;
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException(Loc.Get("WG_Ocr"));

        Assembly Require(string name, string? publicKey = null)
        {
            var path = Path.Combine(directory, name + ".dll");
            var requested = AssemblyName.GetAssemblyName(path);
            if (requested.Name != name || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                publicKey != null && Convert.ToHexString(requested.GetPublicKeyToken() ?? []) != publicKey)
                throw new InvalidOperationException(Loc.Get("WG_Ocr"));

            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            if (!string.Equals(assembly.Location, path, StringComparison.OrdinalIgnoreCase) ||
                requested.FullName != assembly.FullName)
                throw new InvalidOperationException(Loc.Get("WG_Ocr"));
            return assembly;
        }

        var runtime = Require("WinRT.Runtime", "99EA127F02D97709");
        var sdk = Require("Microsoft.Windows.SDK.NET", "31BF3856AD364E35");
        var agent = Require("ScriptManager.Agent");
        static string? Version(Assembly a) =>
            a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (Version(core) is not { Length: > 0 } version || Version(agent) != version ||
            !agent.GetReferencedAssemblies().Any(a => a.FullName == core.FullName) ||
            !agent.GetReferencedAssemblies().Any(a => a.FullName == sdk.FullName) ||
            !sdk.GetReferencedAssemblies().Any(a => a.FullName == runtime.FullName))
            throw new InvalidOperationException(Loc.Get("WG_Ocr"));

        return agent.GetType("ScriptManager.Agent.WeGameOcr", throwOnError: true)!
            .GetMethod(method, BindingFlags.Public | BindingFlags.Static)!
            .CreateDelegate<T>();
    }
}
