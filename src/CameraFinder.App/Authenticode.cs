using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace CameraFinder.App;

/// <summary>
/// Windows code-signature checks (Authenticode): is a file validly signed, and by whom. Used so an update is only
/// installed when it is signed by the same publisher as the running Camera Finder.
/// </summary>
internal static class Authenticode
{
    /// <summary>The signer's subject ("CN=AC Technical, O=..."), or null when the file is not signed.</summary>
    public static string? Signer(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057 // reading the signer of a signed file, not loading a certificate file
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.Subject;
        }
        catch (Exception) { return null; }
    }

    /// <summary>True when Windows says the file's signature is valid (not tampered with, trusted chain).</summary>
    public static bool IsValid(string path)
    {
        var fileInfo = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = Marshal.StringToCoTaskMemUni(path) };
        IntPtr pFile = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
        IntPtr pData = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustData>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,             // WTD_UI_NONE
                fdwRevocationChecks = 0,    // WTD_REVOKE_NONE: works offline on site networks
                dwUnionChoice = 1,          // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,          // WTD_STATEACTION_IGNORE
                dwProvFlags = 0x00001000,   // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            Marshal.StructureToPtr(data, pData, false);
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(IntPtr.Zero, ref action, pData) == 0;
        }
        catch (Exception) { return false; }
        finally
        {
            Marshal.FreeCoTaskMem(fileInfo.pcwszFilePath);
            Marshal.FreeCoTaskMem(pFile);
            Marshal.FreeCoTaskMem(pData);
        }
    }

    /// <summary>
    /// Whether an update may be installed. While this build is unsigned there is nothing to compare with (the SHA-256
    /// check still applies); once it is signed, the update must be validly signed by the same publisher.
    /// </summary>
    public static (bool Ok, string? Why) SamePublisher(string currentExe, string update)
    {
        string? mine = Signer(currentExe);
        if (mine == null) return (true, null);
        string? theirs = Signer(update);
        if (theirs == null) return (false, "the update is not signed");
        if (!IsValid(update)) return (false, "the update's signature is not valid");
        if (!string.Equals(mine, theirs, StringComparison.Ordinal)) return (false, $"the update is signed by someone else ({theirs})");
        return (true, null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, IntPtr pWVTData);
}
