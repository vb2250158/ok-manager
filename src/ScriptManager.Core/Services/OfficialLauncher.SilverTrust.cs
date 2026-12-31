using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Reopening is opt-in. Check both current files; never persist a second root digest or
    // let an unsigned replacement become the authority for its own publisher.
    internal static bool SameSilverSigner(string launcher, string ui)
    {
        using var first = File.OpenRead(launcher);
        using var second = File.OpenRead(ui);
        return SilverSigner(first) is { } a && SilverSigner(second) is { } b && a.AsSpan().SequenceEqual(b);
    }

    // WINTRUST_ACTION_GENERIC_VERIFY_V2, no UI, no network during unattended launch.
    // Read the leaf of the verified signer, not an arbitrary certificate in the PE.
    private static byte[]? SilverSigner(FileStream file)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var info = new TrustFile { Size = Marshal.SizeOf<TrustFile>(), Path = file.Name,
            Handle = file.SafeFileHandle.DangerousGetHandle() };
        var data = new TrustData { Size = Marshal.SizeOf<TrustData>(), Ui = 2, Choice = 1,
            StateAction = 1, Flags = 0x1000, File = Marshal.AllocHGlobal(info.Size) };
        try
        {
            Marshal.StructureToPtr(info, data.File, false);
            try
            {
                if (WinVerifyTrust(-1, ref action, ref data) != 0 || data.State == 0) return null;
                var provider = WTHelperProvDataFromStateData(data.State);
                var signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                var cert = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
                if (cert == 0) return null;
                // CRYPT_PROVIDER_CERT starts with cbStruct followed by an aligned PCCERT_CONTEXT.
                var context = Marshal.ReadIntPtr(cert, IntPtr.Size);
                if (context == 0) return null;
                using var leaf = new X509Certificate2(context);
                return leaf.RawData;
            }
            finally
            {
                data.StateAction = 2; // WTD_STATEACTION_CLOSE
                WinVerifyTrust(-1, ref action, ref data);
                Marshal.DestroyStructure<TrustFile>(data.File);
            }
        }
        finally { Marshal.FreeHGlobal(data.File); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile
    {
        public int Size;
        public string Path;
        public nint Handle, Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size;
        public nint Callback, Client;
        public int Ui, Revocation, Choice;
        public nint File;
        public int StateAction;
        public nint State, Url;
        public int Flags, Context;
        public nint Signatures;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(nint parent, ref Guid action, ref TrustData data);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperProvDataFromStateData(nint state);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvSignerFromChain(nint provider, int index, bool counter, int counterIndex);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvCertFromChain(nint signer, int index);
}
