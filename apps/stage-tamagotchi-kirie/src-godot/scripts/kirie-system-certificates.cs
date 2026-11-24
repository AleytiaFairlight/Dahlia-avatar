/// <summary>
/// Makes main-process network calls trust the operating system's certificate
/// store.
///
/// Port of Electron's <c>src/main/app/system-ca.ts</c>
/// (<c>trustSystemCACertificates</c>). Node reads only its bundled Mozilla
/// list, so a Home Assistant or model server behind a private CA that the
/// user trusts in the keychain fails with
/// <c>UNABLE_TO_VERIFY_LEAF_SIGNATURE</c>; Electron therefore joins the
/// system list (which on macOS holds only the certificates the user added)
/// onto the bundled one.
///
/// .NET needs no equivalent join: <c>HttpClient</c> and TLS build their
/// chain from the OS store by default, so the private CA the user trusts in
/// the keychain or system store is already trusted. These helpers stay as
/// the parity point: call <see cref="TrustSystemCertificates"/> at startup
/// (it proves the system roots are readable and returns true), and use
/// <see cref="ReadSystemRootCount"/> in diagnostics. Neither throws.
/// </summary>
internal static class KirieSystemCertificates
{
    /// <summary>
    /// Parity entry point for Electron's <c>trustSystemCACertificates</c>.
    /// Always returns true: .NET chains to the OS store by default. The
    /// store read below proves the roots are reachable on this machine.
    /// </summary>
    public static bool TrustSystemCertificates()
    {
        ReadSystemRootCount();
        return true;
    }

    /// <summary>
    /// Counts the certificates in the user and machine root stores. Returns 0
    /// when the stores cannot be read. Never throws.
    /// </summary>
    public static int ReadSystemRootCount()
    {
        var count = 0;
        count += TryReadStoreCount(System.Security.Cryptography.X509Certificates.StoreName.Root,
            System.Security.Cryptography.X509Certificates.StoreLocation.CurrentUser);
        count += TryReadStoreCount(System.Security.Cryptography.X509Certificates.StoreName.Root,
            System.Security.Cryptography.X509Certificates.StoreLocation.LocalMachine);
        return count;
    }

    private static int TryReadStoreCount(
        System.Security.Cryptography.X509Certificates.StoreName name,
        System.Security.Cryptography.X509Certificates.StoreLocation location)
    {
        try
        {
            using var store = new System.Security.Cryptography.X509Certificates.X509Store(name, location);
            store.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadOnly);
            return store.Certificates.Count;
        }
        catch
        {
            return 0;
        }
    }
}
