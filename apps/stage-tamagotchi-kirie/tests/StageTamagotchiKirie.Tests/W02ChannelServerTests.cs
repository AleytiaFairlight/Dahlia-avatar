using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

internal static class W02ChannelServerTests
{
    public static void RunAll()
    {
        TestsEnsureDefaults();
        TestsNormalizeApply();
        TestsQrHostsAndUrls();
        TestsQrPayload();
        TestsPortAndIps();
        TestsCertificates();
        TestsTrustPredicate();
        TestsStore();
        TestsServiceLifecycle();
        TestsServiceTlsResolve();
    }

    private static void TestsEnsureDefaults()
    {
        var calls = 0;
        string Generate()
        {
            calls++;
            return "generated-token";
        }

        // Port of config.test.ts: keeps an existing auth token.
        var kept = DahliaServerChannelConfigStore.EnsureDefaults("0.0.0.0", "existing-token", null, Generate);
        AssertEqual(false, kept.Changed, "kept token unchanged");
        AssertEqual("existing-token", kept.Config.AuthToken, "kept token value");
        AssertEqual("0.0.0.0", kept.Config.Hostname, "kept hostname");
        AssertEqual(0, calls, "kept token never generates");

        // Port of config.test.ts: generates a token when the config is missing one.
        var minted = DahliaServerChannelConfigStore.EnsureDefaults("", "", null, Generate);
        AssertEqual(true, minted.Changed, "missing token changed");
        AssertEqual("generated-token", minted.Config.AuthToken, "missing token generated");
        AssertEqual("127.0.0.1", minted.Config.Hostname, "missing hostname defaults to loopback");
        AssertEqual(1, calls, "missing token generates once");

        // Trims what the settings page sends.
        var trimmed = DahliaServerChannelConfigStore.EnsureDefaults("  192.168.1.5  ", "  tok  ", null, Generate);
        AssertEqual(false, trimmed.Changed, "trimmed values unchanged");
        AssertEqual("192.168.1.5", trimmed.Config.Hostname, "hostname trimmed");
        AssertEqual("tok", trimmed.Config.AuthToken, "token trimmed");
        AssertEqual(1, calls, "trimmed values never generate");
    }

    private static void TestsNormalizeApply()
    {
        var fallback = new DahliaServerChannelConfig("192.168.1.5", "fallback-token", new JsonObject { ["cert"] = "c" });

        var passthrough = DahliaServerChannelConfigStore.NormalizeApply(
            null, null, null, hasTlsConfig: false, fallback, static () => "generated");
        AssertEqual("192.168.1.5", passthrough.Hostname, "apply falls back to stored host");
        AssertEqual("fallback-token", passthrough.AuthToken, "apply falls back to stored token");
        AssertEqual(null, passthrough.TlsConfig, "absent tls field clears tls");

        var tls = new JsonObject { ["cert"] = "c", ["key"] = "k" };
        var kept = DahliaServerChannelConfigStore.NormalizeApply(
            "0.0.0.0", "tok", tls, hasTlsConfig: true, fallback, static () => "generated");
        AssertEqual("0.0.0.0", kept.Hostname, "apply hostname wins");
        AssertEqual("tok", kept.AuthToken, "apply token wins");
        AssertEqual("c", kept.TlsConfig?["cert"]?.GetValue<string>(), "apply tls wins");
    }

    private static void TestsQrHostsAndUrls()
    {
        var connection = new List<string> { "127.0.0.1", "192.168.1.20", "192.168.1.10", "::1", "192.168.1.20" };
        AssertEqual(
            "192.168.1.10,192.168.1.20",
            string.Join(',', DahliaServerChannelConfigStore.GetQrHosts("0.0.0.0", connection)),
            "wildcard bind lists reachable hosts sorted");

        AssertEqual(0, DahliaServerChannelConfigStore.GetQrHosts("localhost", connection).Count, "localhost pairs nothing");
        AssertEqual(0, DahliaServerChannelConfigStore.GetQrHosts("127.0.0.1", connection).Count, "loopback pairs nothing");
        AssertEqual(
            "nas.local",
            string.Join(',', DahliaServerChannelConfigStore.GetQrHosts("nas.local", connection)),
            "named host pairs as itself");

        AssertEqual(true, DahliaServerChannelConfigStore.IsLoopbackHost("localhost"), "localhost is loopback");
        AssertEqual(false, DahliaServerChannelConfigStore.IsLoopbackHost("0.0.0.0"), "wildcard is not loopback");
        AssertEqual(false, DahliaServerChannelConfigStore.IsLoopbackHost("nas.local"), "lan host is not loopback");

        AssertEqual(
            "wss://192.168.1.10:6121/ws",
            DahliaServerChannelConfigStore.CreateServerChannelUrl("wss", "192.168.1.10", 6121),
            "ipv4 url");
        AssertEqual(
            "wss://[fe80::1]:6121/ws",
            DahliaServerChannelConfigStore.CreateServerChannelUrl("wss", "fe80::1", 6121),
            "ipv6 url takes brackets");
    }

    private static void TestsQrPayload()
    {
        var payload = DahliaServerChannelConfigStore.CreateQrPayload(["wss://192.168.1.10:6121/ws"], "tok");
        AssertEqual("airi:server-channel", payload.Type, "qr type");
        AssertEqual(1, payload.Version, "qr version");
        AssertEqual("wss://192.168.1.10:6121/ws", payload.Urls[0]?.GetValue<string>(), "qr url");
        AssertEqual("tok", payload.AuthToken, "qr token");

        try
        {
            DahliaServerChannelConfigStore.CreateQrPayload([], "tok");
            throw new InvalidOperationException("Expected an empty url list to throw.");
        }
        catch (InvalidDataException)
        {
        }

        try
        {
            DahliaServerChannelConfigStore.CreateQrPayload(["https://example.com/x"], "tok");
            throw new InvalidOperationException("Expected a non-ws url to throw.");
        }
        catch (InvalidDataException)
        {
        }

        // QR needs TLS first, like Electron (the phone app only connects with wss).
        var noTls = new DahliaServerChannelConfig("0.0.0.0", "tok", null);
        try
        {
            DahliaServerChannelConfigStore.GetQrPayload(noTls, ["192.168.1.10"], 6121);
            throw new InvalidOperationException("Expected a missing tls config to throw.");
        }
        catch (InvalidOperationException error)
        {
            AssertEqual(DahliaServerChannelConfigStore.ServerChannelQrNeedsTls, error.Message, "qr tls message");
        }

        // A loopback bind has no reachable host to pair with.
        var loopback = new DahliaServerChannelConfig("localhost", "tok", new JsonObject());
        try
        {
            DahliaServerChannelConfigStore.GetQrPayload(loopback, ["127.0.0.1"], 6121);
            throw new InvalidOperationException("Expected a loopback bind to throw.");
        }
        catch (InvalidOperationException error)
        {
            AssertEqual(DahliaServerChannelConfigStore.NoReachableHostMessage, error.Message, "qr host message");
        }

        var ready = new DahliaServerChannelConfig("0.0.0.0", "tok", new JsonObject());
        var qr = DahliaServerChannelConfigStore.GetQrPayload(ready, ["192.168.1.10"], 6121);
        AssertEqual("wss://192.168.1.10:6121/ws", qr.Urls[0]?.GetValue<string>(), "qr wss url");
    }

    private static void TestsPortAndIps()
    {
        AssertEqual(6121, DahliaServerChannelConfigStore.ResolvePort(null), "default port");
        AssertEqual(7121, DahliaServerChannelConfigStore.ResolvePort("7121"), "port from environment");
        AssertEqual(6121, DahliaServerChannelConfigStore.ResolvePort("not a port"), "broken port falls back");

        var localIPs = DahliaServerChannelConfigStore.GetLocalIPs();
        AssertEqual(localIPs.Count, localIPs.Distinct().Count(), "local ips deduplicated");

        AssertEqual(
            "nas.local",
            string.Join(',', DahliaServerChannelConfigStore.GetConnectionHosts("nas.local", () => ["10.0.0.9"])),
            "named bind answers itself");
        AssertEqual(
            "10.0.0.9",
            string.Join(',', DahliaServerChannelConfigStore.GetConnectionHosts("0.0.0.0", () => ["10.0.0.9"])),
            "wildcard bind answers local addresses");
        AssertEqual(
            "10.0.0.9",
            string.Join(',', DahliaServerChannelConfigStore.GetConnectionHosts("::", () => ["10.0.0.9"])),
            "ipv6 wildcard bind answers local addresses");

        var domains = DahliaServerChannelConfigStore.GetCertificateDomains("nas.local", "env-host", ["192.168.1.10", "192.168.1.10"]);
        AssertEqual(true, domains.Contains("localhost") && domains.Contains("nas.local"), "cert domains cover loopback and host");
        AssertEqual(true, domains.Contains("192.168.1.10"), "cert domains cover local ips");
        AssertEqual(domains.Count, domains.Distinct().Count(), "cert domains deduplicated");
    }

    private static void TestsCertificates()
    {
        AssertEqual("cert\nca\n", DahliaServerChannelConfigStore.WithCertificateChain("  cert  \n", "ca\n"), "cert chain trims");
        AssertEqual("cert", DahliaServerChannelConfigStore.WithCertificateChain("cert", null), "cert alone stays");

        AssertEqual(false, DahliaServerChannelConfigStore.CertHasAllDomains("not a cert", ["localhost"]), "garbage cert fails closed");

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName("nas.local");
        san.AddIpAddress(IPAddress.Parse("192.168.1.10"));
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var pem = cert.ExportCertificatePem();
        AssertEqual(
            true,
            DahliaServerChannelConfigStore.CertHasAllDomains(pem, ["localhost", "nas.local", "192.168.1.10"]),
            "covering cert reused");
        AssertEqual(
            false,
            DahliaServerChannelConfigStore.CertHasAllDomains(pem, ["localhost", "missing.local"]),
            "stale cert reminted");
    }

    private static void TestsTrustPredicate()
    {
        var domains = new List<string> { "nas.local" };
        AssertEqual(
            true,
            DahliaServerChannelConfigStore.IsTrustedServerChannelCertificate(
                "CERT_AUTHORITY_INVALID", 0, "nas.local", "localhost", "AIRI", "US", "Local", ["AIRI"], domains),
            "self-signed airi cert trusted");
        AssertEqual(
            true,
            DahliaServerChannelConfigStore.IsTrustedServerChannelCertificate(
                "OK", -202, "nas.local", "localhost", "AIRI", "US", "Local", ["AIRI"], domains),
            "error code branch trusted");
        AssertEqual(
            false,
            DahliaServerChannelConfigStore.IsTrustedServerChannelCertificate(
                "OK", 0, "nas.local", "localhost", "AIRI", "US", "Local", ["AIRI"], domains),
            "unrelated verification refused");
        AssertEqual(
            false,
            DahliaServerChannelConfigStore.IsTrustedServerChannelCertificate(
                "CERT_AUTHORITY_INVALID", 0, "evil.example", "localhost", "AIRI", "US", "Local", ["AIRI"], domains),
            "unknown host refused");
        AssertEqual(
            false,
            DahliaServerChannelConfigStore.IsTrustedServerChannelCertificate(
                "CERT_AUTHORITY_INVALID", 0, "nas.local", "localhost", "EVIL", "US", "Local", ["AIRI"], domains),
            "foreign issuer refused");
        AssertEqual(
            false,
            DahliaServerChannelConfigStore.IsTrustedServerChannelCertificate(
                "CERT_AUTHORITY_INVALID", 0, "nas.local", "localhost", "AIRI", "US", "Local", ["OTHER"], domains),
            "foreign organization refused");
    }

    private static void TestsStore()
    {
        var home = Path.Combine(Path.GetTempPath(), $"dahlia-channel-{Guid.NewGuid():N}");
        try
        {
            // A missing file starts from defaults and heals the file.
            var fresh = new DahliaServerChannelStore(home, () => "tok-1");
            AssertEqual("127.0.0.1", fresh.Current.Hostname, "fresh hostname");
            AssertEqual("tok-1", fresh.Current.AuthToken, "fresh token minted");
            AssertEqual(true, File.Exists(Path.Combine(home, "server-channel-config.json")), "fresh file healed");

            // The token survives reloads instead of minting again.
            var reloaded = new DahliaServerChannelStore(home, () => "tok-2");
            AssertEqual("tok-1", reloaded.Current.AuthToken, "token persists");

            // Saving round-trips, cleaning unknown TLS fields like the schema does.
            reloaded.Save(new DahliaServerChannelConfig(
                "0.0.0.0", "tok-1", new JsonObject { ["cert"] = "c", ["key"] = "k" }));
            var saved = new DahliaServerChannelStore(home, () => "tok-3");
            AssertEqual("0.0.0.0", saved.Current.Hostname, "saved hostname");
            AssertEqual("c", saved.Current.TlsConfig?["cert"]?.GetValue<string>(), "saved tls cert");

            // A broken file heals to defaults instead of breaking the host.
            File.WriteAllText(Path.Combine(home, "server-channel-config.json"), "{oops");
            var healed = new DahliaServerChannelStore(home, () => "tok-4");
            AssertEqual("tok-4", healed.Current.AuthToken, "broken file heals with a token");
            AssertEqual(true, JsonNode.Parse(File.ReadAllText(Path.Combine(home, "server-channel-config.json"))) is JsonObject, "healed file parses");

            // Wrong types heal too.
            File.WriteAllText(Path.Combine(home, "server-channel-config.json"), """{"hostname":5,"tlsConfig":[]}""");
            var retyped = new DahliaServerChannelStore(home, () => "tok-5");
            AssertEqual("127.0.0.1", retyped.Current.Hostname, "bad hostname heals");
            AssertEqual(null, retyped.Current.TlsConfig, "bad tls heals to null");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static void TestsServiceLifecycle()
    {
        var logs = new List<string>();
        var store = new DahliaServerChannelStore(null, () => "tok");
        using var service = new DahliaServerChannelService(
            store,
            localIPs: () => ["192.168.1.10"],
            generateToken: () => "tok",
            logger: logs.Add);

        AssertEqual(false, service.IsRunning, "listener starts stopped");
        service.StartAsync().GetAwaiter().GetResult();
        AssertEqual(true, service.IsRunning, "listener starts");
        service.StartAsync().GetAwaiter().GetResult();
        AssertEqual(1, logs.Count(line => line.Contains("WebSocket server started")), "start is idempotent");

        // Applying a new host restarts the listener and persists.
        var applied = service.ApplyConfigAsync(
            new ElectronServerChannelApplyPayload(null, "0.0.0.0", "tok")).GetAwaiter().GetResult();
        AssertEqual("0.0.0.0", applied.Hostname, "apply hostname");
        AssertEqual(true, service.IsRunning, "apply keeps the listener up");
        AssertEqual("0.0.0.0", service.GetConfigAsync().GetAwaiter().GetResult().Hostname, "config reads back");
        AssertEqual("192.168.1.10", string.Join(',', service.GetConnectionHosts()), "wildcard connection hosts");

        // TLS off fails QR closed with Electron's message.
        try
        {
            service.GetQrPayloadAsync().GetAwaiter().GetResult();
            throw new InvalidOperationException("Expected QR without TLS to throw.");
        }
        catch (InvalidOperationException error)
        {
            AssertEqual(DahliaServerChannelConfigStore.ServerChannelQrNeedsTls, error.Message, "service qr tls message");
        }

        // TLS on pairs over wss.
        service.ApplyConfigAsync(
            new ElectronServerChannelApplyPayload(new JsonObject(), "0.0.0.0", "tok")).GetAwaiter().GetResult();
        var qr = service.GetQrPayloadAsync().GetAwaiter().GetResult();
        AssertEqual(
            $"wss://192.168.1.10:{service.Port}/ws",
            qr.Urls[0]?.GetValue<string>(),
            "service qr url");

        service.StopAsync().GetAwaiter().GetResult();
        AssertEqual(false, service.IsRunning, "listener stops");
        AssertEqual(true, logs.Any(line => line.Contains("WebSocket server closed")), "stop logs");
    }

    private static void TestsServiceTlsResolve()
    {
        var home = Path.Combine(Path.GetTempPath(), $"dahlia-channel-tls-{Guid.NewGuid():N}");
        try
        {
            var tls = new JsonObject { ["cert"] = "c" };
            var store = new DahliaServerChannelStore(home, () => "tok");
            store.Save(new DahliaServerChannelConfig("localhost", "tok", tls));

            // No PEM files: TLS stays off, QR fails closed.
            using var bare = new DahliaServerChannelService(
                store, localIPs: () => [], generateToken: () => "tok", userDataDir: home);
            AssertEqual(null, bare.CurrentTls, "missing pem leaves tls off");

            // A covering cert chains with the stored CA.
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Parse("127.0.0.1"));
            san.AddIpAddress(IPAddress.Parse("::1"));
            request.CertificateExtensions.Add(san.Build());
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            var (certPath, keyPath, caCertPath, _) = DahliaServerChannelConfigStore.GetCertificatePaths(home);
            File.WriteAllText(certPath, cert.ExportCertificatePem());
            File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(caCertPath, "ca-cert\n");
            using var chained = new DahliaServerChannelService(
                store, localIPs: () => [], generateToken: () => "tok", userDataDir: home);
            AssertEqual(true, chained.CurrentTls?.Cert.Contains("ca-cert"), "covering cert chains the ca");

            // A stale cert (wrong domains) remints instead of reusing.
            using var staleRsa = RSA.Create(2048);
            var staleRequest = new CertificateRequest("CN=other", staleRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var staleSan = new SubjectAlternativeNameBuilder();
            staleSan.AddDnsName("other.local");
            staleRequest.CertificateExtensions.Add(staleSan.Build());
            using var stale = staleRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            File.WriteAllText(certPath, stale.ExportCertificatePem());
            using var remint = new DahliaServerChannelService(
                store, localIPs: () => [], generateToken: () => "tok", userDataDir: home);
            AssertEqual(null, remint.CurrentTls, "stale cert resolves to no tls");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string label)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected {label} to be '{expected}', got '{actual}'.");
    }
}
