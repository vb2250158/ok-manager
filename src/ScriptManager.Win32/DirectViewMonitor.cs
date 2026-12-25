using System.Runtime.InteropServices;

namespace ScriptManager.Win32;

public static class DirectViewMonitor
{
    private const uint MonitorDefaultToPrimary = 1;

    public static nint Primary => FromPointOrPrimary(Point.Empty);

    internal static nint FromPointOrPrimary(Point point) =>
        MonitorFromPoint(point, MonitorDefaultToPrimary);

    // On x64 POINT occupies one argument slot. Passing X and Y separately
    // makes Windows interpret Y as the fallback flags.
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);
}
