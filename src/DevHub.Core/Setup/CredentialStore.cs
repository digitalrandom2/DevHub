using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace DevHub.Core;

/// <summary>Keeps passwords and keys outside DevHub's own files, database, logs and backups.</summary>
public interface ICredentialStore
{
    bool IsAvailable { get; }
    string? Read(string name);
    void Write(string name, string secret);
    void Delete(string name);
}

/// <summary>Windows Credential Manager. Windows encrypts each entry for the signed-in person.</summary>
public sealed partial class WindowsCredentialStore : ICredentialStore
{
    private const uint Generic = 1, ThisPc = 2;
    private const int NotFound = 1168, MaxBytes = 2560;

    public bool IsAvailable => OperatingSystem.IsWindows();

    public string? Read(string name)
    {
        Need();
        if (!CredRead(Target(name), Generic, 0, out var pointer))
            return Marshal.GetLastPInvokeError() == NotFound ? null : throw Failed();
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return credential.Secret == 0 ? "" : Marshal.PtrToStringUni(credential.Secret, (int)credential.SecretSize / 2);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void Write(string name, string secret)
    {
        Need();
        var bytes = Encoding.Unicode.GetBytes(secret);
        if (bytes.Length > MaxBytes) throw new ArgumentException("The secret is too long for Windows' password store.", nameof(secret));
        var (target, user) = (Marshal.StringToHGlobalUni(Target(name)), Marshal.StringToHGlobalUni("DevHub"));
        var blob = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential { Type = Generic, Target = target, SecretSize = (uint)bytes.Length, Secret = blob, Persist = ThisPc, User = user };
            if (!CredWrite(ref credential, 0)) throw Failed();
        }
        finally
        {
            for (var i = 0; i < bytes.Length; i++) Marshal.WriteByte(blob, i, 0);
            Array.Clear(bytes);
            Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(target);
            Marshal.FreeHGlobal(user);
        }
    }

    public void Delete(string name)
    {
        Need();
        if (!CredDelete(Target(name), Generic, 0) && Marshal.GetLastPInvokeError() != NotFound) throw Failed();
    }

    private static string Target(string name) => "Digital Random DevHub/" + name;

    private static DevHubException Failed() =>
        new("Windows' password store didn't answer.", "Restart the PC, then try again.", inner: new Win32Exception(Marshal.GetLastPInvokeError()));

    private void Need()
    {
        if (!IsAvailable) throw new PlatformNotSupportedException("The password store is only available on Windows.");
    }

    /// <summary>CREDENTIALW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags, Type;
        public nint Target, Comment;
        public long LastWritten;
        public uint SecretSize;
        public nint Secret;
        public uint Persist, AttributeCount;
        public nint Attributes, Alias, User;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out nint credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(ref Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(nint credential);
}
