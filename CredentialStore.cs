using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Notchion;

internal static class CredentialStore
{
    private const string Target = "Notchion/Notion";
    private const uint Generic = 1;
    private const uint PersistLocally = 2;
    private const int NotFound = 1168;
    private const int MaxCredentialBytes = 2560;

    public static NotionSettings? Load()
    {
        if (!CredRead(Target, Generic, 0, out IntPtr pointer))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == NotFound)
                return null;
            throw new Win32Exception(error);
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            var bytes = new byte[credential.Size];
            try
            {
                Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
                return JsonSerializer.Deserialize<NotionSettings>(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public static void Save(NotionSettings settings)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(settings);
        try
        {
            if (bytes.Length > MaxCredentialBytes)
                throw new InvalidOperationException("Connection settings are too large to save.");
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var credential = new Credential
                {
                    Type = Generic,
                    TargetName = Target,
                    Size = (uint)bytes.Length,
                    Blob = pin.AddrOfPinnedObject(),
                    Persist = PersistLocally
                };
                if (!CredWrite(ref credential, 0))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally
            {
                pin.Free();
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static void Clear()
    {
        if (!CredDelete(Target, Generic, 0))
        {
            int error = Marshal.GetLastWin32Error();
            if (error != NotFound)
                throw new Win32Exception(error);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public uint Size;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);
}
