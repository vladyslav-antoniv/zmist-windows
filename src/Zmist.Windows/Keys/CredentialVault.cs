using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Zmist.Core.Keys;

namespace Zmist.Windows.Keys;

/// <summary>
/// API keys in Windows Credential Manager: generic credentials named <c>Zmist/&lt;account&gt;</c>,
/// the key as UTF-8, kept on this computer for this Windows user only (Windows 1.0 spec §8).
/// </summary>
public sealed partial class CredentialVault(string prefix = "Zmist") : IKeyVault
{
    private const uint GenericType = 1;
    private const uint PersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CredWrite(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string targetName, uint type, uint flags, out IntPtr credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string targetName, uint type, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
    private static partial void CredFree(IntPtr buffer);

    private string TargetOf(SecretKind kind) => $"{prefix}/{kind.AccountName()}";

    public string? ReadSecret(SecretKind kind)
    {
        if (!CredRead(TargetOf(kind), GenericType, 0, out var pointer))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == ErrorNotFound ? null : throw new KeyVaultException($"Credential Manager could not read the key (error {error}).");
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            var blob = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, blob, 0, blob.Length);
            return Encoding.UTF8.GetString(blob);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void SaveSecret(string value, SecretKind kind)
    {
        var blob = Encoding.UTF8.GetBytes(SecretFormatting.CleanedKey(value));
        var target = Marshal.StringToCoTaskMemUni(TargetOf(kind));
        var user = Marshal.StringToCoTaskMemUni(kind.AccountName());
        var handle = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            var credential = new Credential
            {
                Type = GenericType,
                TargetName = target,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = handle.AddrOfPinnedObject(),
                Persist = PersistLocalMachine,
                UserName = user,
            };
            bool saved;
            unsafe
            {
                saved = CredWrite(&credential, 0);
            }
            if (!saved)
            {
                throw new KeyVaultException($"Credential Manager could not save the key (error {Marshal.GetLastPInvokeError()}).");
            }
        }
        finally
        {
            handle.Free();
            Array.Clear(blob);
            Marshal.FreeCoTaskMem(target);
            Marshal.FreeCoTaskMem(user);
        }
    }

    public void DeleteSecret(SecretKind kind)
    {
        if (!CredDelete(TargetOf(kind), GenericType, 0))
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != ErrorNotFound)
            {
                throw new KeyVaultException($"Credential Manager could not delete the key (error {error}).");
            }
        }
    }
}
