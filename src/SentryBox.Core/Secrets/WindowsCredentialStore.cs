using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SentryBox.Core;

/// <summary>
/// Contraseñas en el Administrador de credenciales de Windows (credenciales genéricas
/// «SentryBox/&lt;cuenta&gt;», solo para el usuario actual, cifradas por Windows con DPAPI).
/// A diferencia del Llavero de macOS, Windows no pide permiso por entrada: una credencial por
/// contraseña es lo natural y evita el límite de 2,5 KB por credencial.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCredentialStore(string prefix = "SentryBox") : ISecretStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    private string Target(string account) => $"{prefix}/{account}";

    public string? Get(string account)
    {
        if (!CredRead(Target(account), CredTypeGeneric, 0, out var ptr))
        {
            var err = Marshal.GetLastWin32Error();
            return err == ErrorNotFound ? null : throw new Win32Exception(err);
        }
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(ptr);
            if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == IntPtr.Zero) return "";
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.Unicode.GetString(bytes);
        }
        finally { CredFree(ptr); }
    }

    public void Set(string secret, string account)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var cred = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = Target(account),
                UserName = account,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
            };
            if (!CredWrite(ref cred, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            // No dejar la contraseña en memoria no administrada.
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
            Array.Clear(bytes);
        }
    }

    public void Delete(string account)
    {
        if (CredDelete(Target(account), CredTypeGeneric, 0)) return;
        var err = Marshal.GetLastWin32Error();
        if (err != ErrorNotFound) throw new Win32Exception(err);
    }

    public IReadOnlyList<string> Accounts()
    {
        if (!CredEnumerate($"{prefix}/*", 0, out var count, out var list))
        {
            var err = Marshal.GetLastWin32Error();
            return err == ErrorNotFound ? [] : throw new Win32Exception(err);
        }
        try
        {
            var result = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                var cred = Marshal.PtrToStructure<Credential>(Marshal.ReadIntPtr(list, i * IntPtr.Size));
                if (cred.TargetName?.StartsWith(prefix + "/", StringComparison.Ordinal) == true)
                    result.Add(cred.TargetName[(prefix.Length + 1)..]);
            }
            return result;
        }
        finally { CredFree(list); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string? TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerate(string filter, int flags, out int count, out IntPtr credentials);

    [DllImport("advapi32.dll", SetLastError = false)]
    private static extern void CredFree(IntPtr buffer);
}
