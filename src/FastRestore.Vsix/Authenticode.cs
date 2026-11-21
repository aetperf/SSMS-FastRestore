using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace FastRestore.Vsix;

/// <summary>Authenticode check of a file with WinVerifyTrust, offline (no revocation check over the network).</summary>
internal static class Authenticode
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static bool IsValid(string path)
    {
        var fileInfo = new WinTrustFileInfo { StructSize = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo)), FilePath = path };
        IntPtr filePointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
        try
        {
            Marshal.StructureToPtr(fileInfo, filePointer, false);
            var data = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf(typeof(WinTrustData)),
                UIChoice = 2,               // WTD_UI_NONE
                RevocationChecks = 0,       // WTD_REVOKE_NONE
                UnionChoice = 1,            // WTD_CHOICE_FILE
                FileInfo = filePointer,
                StateAction = 0,            // WTD_STATEACTION_IGNORE
                ProvFlags = 0x00001000,     // WTD_CACHE_ONLY_URL_RETRIEVAL: never go to the network
            };
            Guid action = GenericVerifyV2;
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data) == 0;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(filePointer);
        }
    }

    public static string? Subject(string path)
    {
        try
        {
            return new X509Certificate2(X509Certificate.CreateFromSignedFile(path)).Subject;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        [MarshalAs(UnmanagedType.LPWStr)] public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UIChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        [MarshalAs(UnmanagedType.LPWStr)] public string? UrlReference;
        public uint ProvFlags;
        public uint UIContext;
        public IntPtr SignatureSettings;
    }
}
