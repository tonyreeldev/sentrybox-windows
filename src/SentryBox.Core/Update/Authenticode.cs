using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace SentryBox.Core.Update;

/// <summary>
/// Firma Authenticode de un .exe: comprueba que la firma está íntegra (WinVerifyTrust) y devuelve la huella del
/// certificado que firmó. Se acepta un certificado propio (autofirmado, sin raíz de confianza en el equipo): lo que
/// importa es que coincida con el que firmó la app instalada, como en la Mac.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Authenticode
{
    /// <summary>Huella (SHA-1, mayúsculas) del firmante si la firma está íntegra; null sin firma o alterada.</summary>
    public static string? SignerThumbprint(string path)
    {
        if (!File.Exists(path)) return null;
        var result = Verify(path);
        // 0 = válida y de confianza; raíz no confiable / cadena incompleta = íntegra pero con certificado propio.
        if (result is not (0 or CertUntrustedRoot or CertChaining)) return null;
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.Thumbprint.ToUpperInvariant();
        }
        catch (Exception) { return null; }
    }

    private const int CertUntrustedRoot = unchecked((int)0x800B0109);
    private const int CertChaining = unchecked((int)0x800B010A);

    private static int Verify(string path)
    {
        var file = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = path };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(file, filePtr, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE (sin conexión a internet)
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = filePtr,
                dwStateAction = 0,
                dwProvFlags = 0x00000080 | 0x00001000, // WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data);
        }
        finally { Marshal.FreeHGlobal(filePtr); }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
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
}
