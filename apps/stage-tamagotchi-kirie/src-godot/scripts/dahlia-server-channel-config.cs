using System.Formats.Asn1;
using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// The channel server's persisted config: which host the WebSocket server
/// binds, the pairing token the phone app presents, and the TLS material the
/// QR payload demands. Mirrors
/// <c>ElectronServerChannelConfig</c> (shared <c>eventa/index.ts</c>).
/// </summary>
internal sealed record DahliaServerChannelConfig(
    string Hostname,
    string AuthToken,
    JsonNode? TlsConfig);

/// <summary>
/// Port of Electron's channel server config plumbing
/// (<c>src/main/services/airi/channel-server/config.ts</c>,
/// <c>index.ts</c>, <c>packages/stage-shared/src/server-channel-qr.ts</c> and
/// the host half of <c>packages/server-runtime/src/server/index.ts</c>):
/// config defaults, the persisted store, QR host/URL/payload building, local
/// IP listing, and certificate reuse checks. Pure .NET only, so the tests
/// cover it without the engine.
/// </summary>
internal static class DahliaServerChannelConfigStore
{
    public const string DefaultHostname = "127.0.0.1";
    public const int DefaultPort = 6121;

    /// <summary>
    /// Port of <c>SERVER_CHANNEL_QR_NEEDS_TLS</c>: a phone only connects with
    /// wss:// (stage-ui enforces loopback ws), so the QR code never hands out
    /// a ws:// address on the network.
    /// </summary>
    public const string ServerChannelQrNeedsTls =
        "Turn on the secure connection (TLS) for the server channel before you pair a phone. Without it the pairing token would cross the network unencrypted, and the phone app only connects with TLS.";

    public const string NoReachableHostMessage =
        "No reachable private LAN address is available for the current server channel host.";

    public const string QrPayloadType = "airi:server-channel";
    public const int QrPayloadVersion = 1;

    private static readonly string[] VirtualInterfacePrefixes =
    [
        "vboxnet", "vmnet", "docker", "br-", "veth", "utun", "wg", "tap", "tun",
    ];

    private static readonly HashSet<string> LoopbackHosts = new(StringComparer.Ordinal)
    {
        "localhost", "127.0.0.1", "::1",
    };

    /// <summary>
    /// Port of <c>ensureServerChannelConfigDefaults</c>: trims both fields,
    /// fills a blank host with loopback and mints a token when missing.
    /// <c>Changed</c> mirrors the JSON comparison (only host/token can flip
    /// it: the TLS value feeds both sides, like Electron's).
    /// </summary>
    public static (bool Changed, DahliaServerChannelConfig Config) EnsureDefaults(
        string? hostname,
        string? authToken,
        JsonNode? tlsConfig,
        Func<string> generateToken)
    {
        var nextHostname = hostname?.Trim();
        if (string.IsNullOrEmpty(nextHostname))
        {
            nextHostname = DefaultHostname;
        }

        var trimmedToken = authToken?.Trim() ?? string.Empty;
        var next = new DahliaServerChannelConfig(
            nextHostname,
            string.IsNullOrEmpty(trimmedToken) ? generateToken() : trimmedToken,
            tlsConfig);

        var changed = next.Hostname != (hostname?.Trim() is string raw && raw.Length > 0 ? raw : DefaultHostname)
            || next.AuthToken != trimmedToken;
        return (changed, next);
    }

    /// <summary>
    /// Port of <c>normalizeChannelServerOptions</c>: each sent field wins
    /// over the stored config (the Eventa record carries every field, so a
    /// missing one arrives as null and falls back), an absent TLS field
    /// clears TLS, and the result passes through
    /// <see cref="EnsureDefaults"/>.
    /// </summary>
    public static DahliaServerChannelConfig NormalizeApply(
        string? hostname,
        string? authToken,
        JsonNode? tlsConfig,
        bool hasTlsConfig,
        DahliaServerChannelConfig fallback,
        Func<string> generateToken)
    {
        return EnsureDefaults(
            hostname ?? fallback.Hostname,
            authToken ?? fallback.AuthToken,
            hasTlsConfig ? tlsConfig : null,
            generateToken).Config;
    }

    /// <summary>Port of <c>getServerChannelPort</c>.</summary>
    public static int ResolvePort(string? envValue)
    {
        return int.TryParse(envValue, out var port) ? port : DefaultPort;
    }

    /// <summary>Port of <c>getServerChannelPort</c>, reading the environment.</summary>
    public static int GetServerChannelPort()
    {
        return ResolvePort(Environment.GetEnvironmentVariable("SERVER_CHANNEL_PORT"));
    }

    /// <summary>Port of <c>isLoopbackHost</c>.</summary>
    public static bool IsLoopbackHost(string? host)
    {
        return host is not null && LoopbackHosts.Contains(host);
    }

    /// <summary>
    /// Port of <c>getServerChannelQrHosts</c>: a wildcard bind lists every
    /// reachable non-loopback address, a loopback bind has nothing to pair,
    /// and a named host pairs as itself.
    /// </summary>
    public static IReadOnlyList<string> GetQrHosts(string hostname, IReadOnlyList<string> connectionHosts)
    {
        if (hostname == "0.0.0.0")
        {
            return connectionHosts
                .Where(host => !IsLoopbackHost(host))
                .Distinct()
                .OrderBy(host => host, StringComparer.Ordinal)
                .ToList();
        }

        if (IsLoopbackHost(hostname))
        {
            return [];
        }

        return [hostname];
    }

    /// <summary>
    /// Port of <c>createServerChannelUrl</c>: IPv6 hosts take brackets.
    /// The <c>/ws</c> path stays identical to the server-runtime and
    /// server-sdk literals (see the TODO there about deduplicating it).
    /// </summary>
    public static string CreateServerChannelUrl(string protocol, string host, int port)
    {
        var urlHost = host.Contains(':') && !(host.StartsWith('[') && host.EndsWith(']'))
            ? $"[{host}]"
            : host;
        return $"{protocol}://{urlHost}:{port}/ws";
    }

    /// <summary>
    /// Port of <c>createServerChannelQrPayload</c> (valibot schema as
    /// checks): the phone app rejects anything but this type/version, at
    /// least one ws(s) URL, and a token string.
    /// </summary>
    public static ElectronServerChannelQrPayload CreateQrPayload(IReadOnlyList<string> urls, string authToken)
    {
        if (urls.Count == 0)
        {
            throw new InvalidDataException("The QR payload needs at least one server URL.");
        }

        var normalized = new JsonArray();
        foreach (var url in urls)
        {
            normalized.Add(NormalizeQrUrl(url));
        }

        return new ElectronServerChannelQrPayload(QrPayloadType, QrPayloadVersion, normalized, authToken);
    }

    /// <summary>
    /// Port of <c>getServerChannelQrPayload</c>: needs reachable hosts and
    /// TLS, then hands out wss:// URLs only, never ws:// on the network.
    /// </summary>
    public static ElectronServerChannelQrPayload GetQrPayload(
        DahliaServerChannelConfig config,
        IReadOnlyList<string> connectionHosts,
        int port)
    {
        var hosts = GetQrHosts(config.Hostname, connectionHosts);
        if (hosts.Count == 0)
        {
            throw new InvalidOperationException(NoReachableHostMessage);
        }

        if (config.TlsConfig is null)
        {
            throw new InvalidOperationException(ServerChannelQrNeedsTls);
        }

        return CreateQrPayload(
            hosts.Select(host => CreateServerChannelUrl("wss", host, port)).ToList(),
            config.AuthToken);
    }

    private static string NormalizeQrUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeWs && parsed.Scheme != Uri.UriSchemeWss)
            || string.IsNullOrEmpty(parsed.Host))
        {
            throw new InvalidDataException($"Expected a ws or wss URL, got \"{url}\".");
        }

        return parsed.AbsoluteUri;
    }

    /// <summary>
    /// Port of <c>getConnectionHost</c>: a wildcard bind is reachable on
    /// every local address, any other bind answers its own host.
    /// </summary>
    public static IReadOnlyList<string> GetConnectionHosts(string hostname, Func<IReadOnlyList<string>> localIPs)
    {
        if (hostname is "0.0.0.0" or "::")
        {
            return localIPs();
        }

        return [hostname];
    }

    /// <summary>
    /// Port of <c>getLocalIPs</c>: de-duplicated interface addresses,
    /// skipping virtual adapters; zone ids (<c>fe80::1%eth0</c>) are
    /// stripped like the Electron original.
    /// </summary>
    public static IReadOnlyList<string> GetLocalIPs()
    {
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return [];
        }

        foreach (var adapter in interfaces)
        {
            var name = adapter.Name.ToLowerInvariant();
            if (VirtualInterfacePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            {
                continue;
            }

            IPInterfaceProperties? properties;
            try
            {
                properties = adapter.GetIPProperties();
            }
            catch
            {
                continue;
            }

            foreach (var unicast in properties.UnicastAddresses)
            {
                var address = unicast.Address.ToString();
                var zone = address.IndexOf('%');
                if (zone >= 0)
                {
                    address = address[..zone];
                }

                if (address.Length > 0)
                {
                    addresses.Add(address);
                }
            }
        }

        return addresses.ToList();
    }

    /// <summary>
    /// Port of <c>getCertificateDomains</c>: loopback names, the configured
    /// host (or <c>SERVER_RUNTIME_HOSTNAME</c> when unset), and every local
    /// IP a phone might reach.
    /// </summary>
    public static IReadOnlyList<string> GetCertificateDomains(
        string? configHostname,
        string? runtimeHostnameEnv,
        IReadOnlyList<string> localIPs)
    {
        var hostname = string.IsNullOrEmpty(configHostname) ? runtimeHostnameEnv : configHostname;
        var domains = new List<string> { "localhost", "127.0.0.1", "::1" };
        if (!string.IsNullOrEmpty(hostname))
        {
            domains.Add(hostname);
        }

        domains.AddRange(localIPs);
        return domains.Distinct().ToList();
    }

    /// <summary>The PEM files under the app's user data folder (same names as Electron).</summary>
    public static (string CertPath, string KeyPath, string CaCertPath, string CaKeyPath) GetCertificatePaths(
        string userDataDir)
    {
        return (
            Path.Combine(userDataDir, "websocket-cert.pem"),
            Path.Combine(userDataDir, "websocket-key.pem"),
            Path.Combine(userDataDir, "websocket-ca-cert.pem"),
            Path.Combine(userDataDir, "websocket-ca-key.pem"));
    }

    /// <summary>Port of <c>withCertificateChain</c>.</summary>
    public static string WithCertificateChain(string cert, string? caCert)
    {
        return caCert is null ? cert : $"{cert.Trim()}\n{caCert.Trim()}\n";
    }

    /// <summary>
    /// Port of <c>certHasAllDomains</c>: the stored cert is reused only when
    /// its subjectAltName still covers every domain a phone might use.
    /// Anything unreadable fails closed (a fresh cert is minted instead).
    /// </summary>
    public static bool CertHasAllDomains(string certPem, IReadOnlyCollection<string> domains)
    {
        try
        {
            using var cert = X509Certificate2.CreateFromPem(certPem);
            var sans = ReadSubjectAltNames(cert);
            return domains.All(sans.Contains);
        }
        catch
        {
            return false;
        }
    }

    private static HashSet<string> ReadSubjectAltNames(X509Certificate2 cert)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var extension in cert.Extensions)
        {
            if (extension.Oid?.Value != "2.5.29.17")
            {
                continue;
            }

            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER);
            var sequence = reader.ReadSequence();
            while (sequence.HasData)
            {
                var tag = sequence.PeekTag();
                if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 2)
                {
                    names.Add(sequence.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 2)));
                }
                else if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 7)
                {
                    var bytes = sequence.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 7));
                    names.Add(new System.Net.IPAddress(bytes).ToString());
                }
                else
                {
                    sequence.ReadEncodedValue();
                }
            }
        }

        return names;
    }

    /// <summary>
    /// Port of <c>isTrustedServerChannelCertificate</c>: the pure check
    /// behind Electron's <c>setCertificateVerifyProc</c> override. Kirie has
    /// no WebView certificate hook to call it from (see the service notes),
    /// so it stays a documented pure predicate for that future wiring.
    /// </summary>
    public static bool IsTrustedServerChannelCertificate(
        string verificationResult,
        int errorCode,
        string hostname,
        string subjectCommonName,
        string issuerCommonName,
        string? issuerCountry,
        string? issuerLocality,
        IReadOnlyList<string> issuerOrganizations,
        IReadOnlyCollection<string> certificateDomains)
    {
        if (verificationResult is not ("CERT_AUTHORITY_INVALID" or "ERR_CERT_AUTHORITY_INVALID")
            && errorCode != -202)
        {
            return false;
        }

        if (!certificateDomains.Contains(hostname))
        {
            return false;
        }

        return subjectCommonName == "localhost"
            && issuerCommonName == "Dahlia"
            && issuerCountry == "US"
            && issuerLocality == "Local"
            && issuerOrganizations.Contains("Dahlia");
    }
}

/// <summary>
/// The persisted channel-server config: <c>server-channel-config.json</c> in
/// the app's user data folder, like Electron's
/// <c>createConfig('server-channel', 'config.json', ...)</c> with
/// <c>autoHeal</c>. A missing or broken file heals to defaults (minting a
/// token); unknown keys are ignored. Pass no directory for a purely
/// in-memory store. Never throws and never touches the engine.
/// </summary>
internal sealed class DahliaServerChannelStore
{
    private const string FileName = "server-channel-config.json";

    private readonly string? _filePath;
    private DahliaServerChannelConfig _current;

    public DahliaServerChannelStore(string? userDataDir = null)
        : this(userDataDir, static () => Guid.NewGuid().ToString("D"))
    {
    }

    internal DahliaServerChannelStore(string? userDataDir, Func<string> generateToken)
    {
        _filePath = userDataDir is null ? null : Path.Combine(userDataDir, FileName);
        _current = Load(_filePath, generateToken);
    }

    public DahliaServerChannelConfig Current
    {
        get
        {
            lock (this)
            {
                return _current;
            }
        }
    }

    public void Save(DahliaServerChannelConfig config)
    {
        lock (this)
        {
            _current = config;
        }

        if (_filePath is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? string.Empty);
            File.WriteAllText(_filePath, Serialize(config));
        }
        catch
        {
            // The settings page already answered; a failed save must not break the host.
        }
    }

    internal static string Serialize(DahliaServerChannelConfig config)
    {
        var root = new JsonObject
        {
            ["authToken"] = config.AuthToken,
            ["hostname"] = config.Hostname,
            ["tlsConfig"] = config.TlsConfig?.DeepClone(),
        };
        return root.ToJsonString() + "\n";
    }

    private static DahliaServerChannelConfig Load(string? filePath, Func<string> generateToken)
    {
        JsonNode? raw = null;
        var valid = false;
        if (filePath is not null)
        {
            try
            {
                raw = JsonNode.Parse(File.ReadAllText(filePath));
                valid = true;
            }
            catch
            {
                valid = false;
            }
        }

        var parsed = valid && raw is JsonObject root ? ReadConfig(root) : null;
        var stored = parsed
            ?? new DahliaServerChannelConfig(
                DahliaServerChannelConfigStore.DefaultHostname, string.Empty, null);
        var (changed, normalized) = DahliaServerChannelConfigStore.EnsureDefaults(
            stored.Hostname,
            stored.AuthToken,
            stored.TlsConfig,
            generateToken);

        if (filePath is not null && (parsed is null || changed))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? string.Empty);
                File.WriteAllText(filePath, Serialize(normalized));
            }
            catch
            {
                // Healing is best-effort; the in-memory value still wins.
            }
        }

        return normalized;
    }

    private static DahliaServerChannelConfig? ReadConfig(JsonObject root)
    {
        string? hostname = null;
        if (root.TryGetPropertyValue("hostname", out var hostnameNode))
        {
            if (hostnameNode?.GetValueKind() != JsonValueKind.String)
            {
                return null;
            }

            hostname = hostnameNode.GetValue<string>();
        }

        string? authToken = null;
        if (root.TryGetPropertyValue("authToken", out var tokenNode))
        {
            if (tokenNode?.GetValueKind() != JsonValueKind.String)
            {
                return null;
            }

            authToken = tokenNode.GetValue<string>();
        }

        JsonNode? tlsConfig = null;
        if (root.TryGetPropertyValue("tlsConfig", out var tlsNode)
            && tlsNode is not null
            && tlsNode.GetValueKind() is not JsonValueKind.Null)
        {
            if (tlsNode is not JsonObject tlsObject)
            {
                return null;
            }

            var cleaned = new JsonObject();
            foreach (var field in new[] { "cert", "key", "passphrase" })
            {
                if (!tlsObject.TryGetPropertyValue(field, out var fieldNode))
                {
                    continue;
                }

                if (fieldNode?.GetValueKind() != JsonValueKind.String)
                {
                    return null;
                }

                cleaned[field] = fieldNode.GetValue<string>();
            }

            tlsConfig = cleaned;
        }

        return new DahliaServerChannelConfig(hostname ?? string.Empty, authToken ?? string.Empty, tlsConfig);
    }
}
