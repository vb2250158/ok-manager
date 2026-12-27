using System.Text;

namespace ScriptManager.Core.Services;

/// <summary>
/// Resolves manifest output encoding names (including legacy Windows code pages such as
/// <c>gbk</c>, <c>cp936</c>, and <c>ansi</c> for the OS active ANSI code page).
/// </summary>
public static class ProcessOutputEncoding
{
    private static int _providerRegistered;

    public static Encoding? Resolve(string? encodingName, out bool isUnknown)
    {
        isUnknown = false;
        if (string.IsNullOrWhiteSpace(encodingName))
            return null;

        EnsureCodePagesRegistered();

        var trimmed = encodingName.Trim();
        if (string.Equals(trimmed, "ansi", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "system", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "default", StringComparison.OrdinalIgnoreCase))
        {
            // The provider has no entry for a UTF-8 (65001) system code page and returns null.
            return CodePagesEncodingProvider.Instance.GetEncoding(0) ?? new UTF8Encoding(false);
        }

        try
        {
            var encoding = Encoding.GetEncoding(trimmed);
            // Encoding.UTF8 writes a BOM preamble; decoding never needs one.
            return encoding.CodePage == 65001 ? new UTF8Encoding(false) : encoding;
        }
        catch (ArgumentException)
        {
            isUnknown = true;
            return null;
        }
    }

    private static void EnsureCodePagesRegistered()
    {
        if (Interlocked.Exchange(ref _providerRegistered, 1) == 0)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
    }
}
