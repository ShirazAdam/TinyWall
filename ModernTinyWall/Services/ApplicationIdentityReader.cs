using ModernTinyWall.Models;
using Microsoft.Win32.SafeHandles;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ModernTinyWall.Services;

/// <summary>
/// Reads an executable's cryptographic identity from one open handle: the file is opened without write sharing, so its
/// SHA-256 hash, its embedded Authenticode signature and the signer's certificate all describe the same file contents.
/// This reflects the file on disk at the time of the check, not necessarily the image of a process already running.
/// </summary>
internal static partial class ApplicationIdentityReader
{
    internal const long MaximumLength = 1024L * 1024 * 1024;

    public static ApplicationIdentityReading Read(string path)
    {
        if (ConnectionHistoryService.NormaliseExecutablePath(path) is not { } normalised)
            return ApplicationIdentityReading.Failed("the path is not a full executable path.");
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(normalised, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ApplicationIdentityReading.Failed("the file was not found.");
        }
        catch (UnauthorizedAccessException)
        {
            return ApplicationIdentityReading.Failed("access to the file was denied.");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return ApplicationIdentityReading.Failed($"the file could not be opened without allowing changes ({ex.Message}).");
        }

        using (handle)
        {
            try
            {
                var finalPath = GetFinalPath(handle);
                if (finalPath is null)
                    return ApplicationIdentityReading.Failed("its location could not be confirmed.");
                if (!string.Equals(finalPath, normalised, StringComparison.OrdinalIgnoreCase))
                    return ApplicationIdentityReading.Failed("the path leads to a different file location (for example through a link), so it was not compared.");
                var length = RandomAccess.GetLength(handle);
                if (length > MaximumLength)
                    return ApplicationIdentityReading.Failed("the file is too large to check.");
                var hash = HashFile(handle, length);
                return VerifySignature(handle, normalised, hash, length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ExternalException)
            {
                return ApplicationIdentityReading.Failed($"the file could not be read ({ex.Message}).");
            }
        }
    }

    private static string HashFile(SafeFileHandle handle, long length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long offset = 0;
        while (offset < length)
        {
            var read = RandomAccess.Read(handle, buffer, offset);
            if (read == 0)
                break;
            hash.AppendData(buffer, 0, read);
            offset += read;
        }
        if (offset != length)
            throw new IOException("The file length changed while it was being read.");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static unsafe uint GetFinalPathNameByHandle(SafeFileHandle file, char[] buffer, uint length, uint flags)
    {
        fixed (char* path = buffer)
            return GetFinalPathNameByHandle(file, path, length, flags);
    }

    private static string? GetFinalPath(SafeFileHandle handle)
    {
        var buffer = new char[1024];
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0)
            return null;
        if (length >= buffer.Length)
        {
            buffer = new char[length + 1];
            length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length)
                return null;
        }
        return ConnectionHistoryService.NormaliseExecutablePath(new string(buffer, 0, (int)length));
    }

    private static unsafe ApplicationIdentityReading VerifySignature(SafeFileHandle handle, string path, string hash, long length)
    {
        var added = false;
        handle.DangerousAddRef(ref added);
        try
        {
            fixed (char* filePath = path)
            {
                var file = new WinTrustFileInfo
                {
                    StructSize = (uint)sizeof(WinTrustFileInfo),
                    FilePath = (IntPtr)filePath,
                    FileHandle = handle.DangerousGetHandle()
                };
                var data = new WinTrustData
                {
                    StructSize = (uint)sizeof(WinTrustData),
                    UIChoice = NoTrustUI,
                    RevocationChecks = CheckWholeChain,
                    UnionChoice = FileSubject,
                    FileInfo = (IntPtr)(&file),
                    StateAction = VerifyState,
                    ProviderFlags = CacheOnlyUrlRetrieval | CheckChainRevocation | DisableMD2AndMD4
                };
                try
                {
                    var status = unchecked((uint)WinVerifyTrust(IntPtr.Zero, GenericVerifyAction, ref data));
                    switch (status)
                    {
                        case 0:
                            var (publisher, thumbprint) = ReadSigner(data.StateData);
                            return publisher is null || thumbprint is null
                                ? ApplicationIdentityReading.Failed("Windows trusts the signature but its signer could not be read.")
                                : new(new ExecutableIdentity(hash, length, ApplicationSignatureState.Valid, publisher, thumbprint), null);
                        case 0x800B0100 or 0x800B0003 or 0x800B0001:
                            return new(new ExecutableIdentity(hash, length, ApplicationSignatureState.Missing, null, null), null);
                        case 0x80092012 or 0x80092013:
                            return ApplicationIdentityReading.Failed("the signer's revocation status was not available offline, so the signature could not be checked.");
                        default:
                            return new(new ExecutableIdentity(hash, length, ApplicationSignatureState.NotTrusted, null, null), null);
                    }
                }
                finally
                {
                    data.StateAction = CloseState;
                    WinVerifyTrust(IntPtr.Zero, GenericVerifyAction, ref data);
                }
            }
        }
        finally
        {
            if (added)
                handle.DangerousRelease();
        }
    }

    private static (string? Publisher, string? Thumbprint) ReadSigner(IntPtr stateData)
    {
        if (stateData == IntPtr.Zero)
            return (null, null);
        var provider = WTHelperProvDataFromStateData(stateData);
        var signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
        var certificate = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
        // CRYPT_PROVIDER_CERT starts with a DWORD size followed by the pointer-aligned PCCERT_CONTEXT.
        var context = certificate == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(certificate, IntPtr.Size);
        if (context == IntPtr.Zero)
            return (null, null);
        using var leaf = new X509Certificate2(context);
        var name = leaf.GetNameInfo(X509NameType.SimpleName, false)?.Trim();
        var organisation = leaf.SubjectName.EnumerateRelativeDistinguishedNames()
            .Where(part => !part.HasMultipleElements && part.GetSingleElementType().Value == "2.5.4.10")
            .Select(part => part.GetSingleElementValue()?.Trim())
            .FirstOrDefault(value => !string.IsNullOrEmpty(value));
        var publisher = string.IsNullOrEmpty(name) ? organisation
            : organisation is null || string.Equals(organisation, name, StringComparison.Ordinal) ? name
            : $"{name} ({organisation})";
        return (publisher, leaf.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SIPClientData;
        public uint UIChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr URLReference;
        public uint ProviderFlags;
        public uint UIContext;
        public IntPtr SignatureSettings;
    }

    private static readonly Guid GenericVerifyAction = new(0x00aac56b, 0xcd44, 0x11d0, 0x8c, 0xc2, 0x00, 0xc0, 0x4f, 0xc2, 0x95, 0xee);
    private const uint NoTrustUI = 2;
    private const uint CheckWholeChain = 1;
    private const uint FileSubject = 1;
    private const uint VerifyState = 1;
    private const uint CloseState = 2;
    private const uint CacheOnlyUrlRetrieval = 0x00001000;
    private const uint CheckChainRevocation = 0x00000040;
    private const uint DisableMD2AndMD4 = 0x00002000;

    [LibraryImport("wintrust.dll", EntryPoint = "WinVerifyTrust")]
    private static partial int WinVerifyTrust(IntPtr window, in Guid action, ref WinTrustData data);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperGetProvSignerFromChain(IntPtr providerData, uint signerIndex, int counterSigner, uint counterSignerIndex);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint certificateIndex);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);
}
