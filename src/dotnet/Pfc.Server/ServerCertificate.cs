// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Pfc.Contracts;

namespace Pfc.Server;

/// <summary>
/// The server's self-signed ECDSA P-256 certificate: generated on first start, valid 10 years, persisted as PFX in the
/// data directory and reused. Clients pin the SPKI hash, so renewing means pairing again.
/// </summary>
/// <remarks>
/// The PFX has no password; the file is protected by permissions instead: mode 0600 on Unix, an ACL with only the
/// current user on Windows. A password stored next to the file would add nothing.
/// </remarks>
internal static class ServerCertificate
{
    public const string FileName = "pfc-server.pfx";
    private static readonly TimeSpan Validity = TimeSpan.FromDays(3650);
    private static readonly TimeSpan RenewWithin = TimeSpan.FromDays(30);

    public static X509Certificate2 LoadOrCreate(string dataDirectory, IPAddress bindAddress, TimeProvider time)
    {
        Directory.CreateDirectory(dataDirectory);
        string path = Path.Combine(dataDirectory, FileName);
        DateTimeOffset now = time.GetUtcNow();
        if (File.Exists(path))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(path, null);
                if (existing.HasPrivateKey && existing.NotAfter.ToUniversalTime() > now.UtcDateTime + RenewWithin && existing.NotBefore.ToUniversalTime() <= now.UtcDateTime)
                {
                    return existing;
                }

                existing.Dispose();
            }
            catch (CryptographicException)
            {
                // Corrupt or unreadable: replace it. Clients have to pair again.
            }
        }

        X509Certificate2 created = Create(bindAddress, now);
        byte[] pfx = created.Export(X509ContentType.Pfx);
        string temp = path + ".tmp";
        WriteRestricted(temp, pfx);
        File.Move(temp, path, overwrite: true);
        CryptographicOperations.ZeroMemory(pfx);
        // Re-load from the persisted bytes so the key is usable by SChannel (Windows) as well.
        created.Dispose();
        return X509CertificateLoader.LoadPkcs12FromFile(path, null);
    }

    internal static X509Certificate2 Create(IPAddress bindAddress, DateTimeOffset now)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Presenter for Church", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        if (!IPAddress.Any.Equals(bindAddress) && !IPAddress.IPv6Any.Equals(bindAddress) && !IPAddress.IsLoopback(bindAddress))
        {
            san.AddIpAddress(bindAddress);
        }

        request.CertificateExtensions.Add(san.Build());
        using X509Certificate2 cert = request.CreateSelfSigned(now.AddMinutes(-5), now.Add(Validity));
        // Export + import detaches the certificate from the ephemeral ECDsa instance.
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>
    /// Creates the file already restricted to the current user (mode 0600 on Unix, a protected ACL with only the current user on
    /// Windows), so the private key is never readable by others, not even briefly.
    /// </summary>
    internal static void WriteRestricted(string path, byte[] content)
    {
        if (File.Exists(path))
        {
            File.Delete(path); // a leftover from a crashed start: never reuse its (possibly wider) permissions
        }

        if (OperatingSystem.IsWindows())
        {
            WriteRestrictedWindows(path, content);
            return;
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using var stream = new FileStream(path, options);
        stream.Write(content);
    }

    [SupportedOSPlatform("windows")]
    private static void WriteRestrictedWindows(string path, byte[] content)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        SecurityIdentifier user = WindowsIdentity.GetCurrent().User!;
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        using FileStream stream = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.ChangePermissions, FileShare.None, 4096, FileOptions.None, security);
        stream.Write(content);
    }
}
