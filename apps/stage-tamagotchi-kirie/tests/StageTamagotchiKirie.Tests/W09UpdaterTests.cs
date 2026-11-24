using System.Text.Json;

/// <summary>
/// Dahlia: updater/release parity tests against the Electron host
/// (apps/stage-tamagotchi/src/main/services/electron/auto-updater.ts,
/// dahlia-auto-update.ts, dahlia-release-server.ts, dahlia-update-cleanup.ts).
/// The coordinator wires RunAll into the shared harness; asserts stay local here.
/// </summary>
internal static class W09UpdaterTests
{
    public static void RunAll()
    {
        TestsVersionParsingHardening();
        TestsVersionEpoch();
        TestsAtomExtraction();
        TestsFeedOrigin();
        TestsCleanupEpoch();
        TestsPendingInstallSweep();
        TestsManifestNames();
        TestsStartupInstall();
    }

    private static void TestsVersionParsingHardening()
    {
        // A huge core never throws: it reads as unparseable.
        AssertEqual(false, DahliaAppVersion.TryParse("99999999999999999999.0.0", out _, out _, out _, out _), "overflowing major does not parse");
        AssertEqual(false, DahliaAppVersion.TryParse("0.99999999999999999999.0", out _, out _, out _, out _), "overflowing minor does not parse");
        AssertEqual<string?>(null, DahliaUpdateCleanup.ReleaseFileVersion("Dahlia-Kirie-99999999999999999999.0.0-windows-x64-setup.exe"), "overflowing file version reads as no version");

        // Build metadata never affects precedence (semver 10), like the desktop host.
        AssertEqual(true, DahliaAppVersion.TryParse("1.2.3+build-1", out var major, out _, out _, out _), "build metadata parses");
        AssertEqual(1, major, "build metadata keeps the core");
        AssertEqual(0, DahliaAppVersion.Compare("1.2.3+build-1", "1.2.3"), "build metadata ignored in precedence");

        AssertEqual(true, DahliaAppVersion.TryParse("  0.9.0  ", out _, out _, out _, out _), "surrounding whitespace parses");

        // Prerelease identifiers may carry hyphens (semver 9); they compare as one part.
        AssertEqual(true, DahliaAppVersion.TryParse("1.0.0-beta-1", out _, out _, out _, out var lane), "hyphenated prerelease parses");
        AssertEqual("beta-1", string.Join('.', lane), "hyphenated prerelease stays one part");
        AssertEqual(true, DahliaAppVersion.Compare("1.0.0-beta-1", "1.0.0-beta") > 0, "longer prerelease is newer");

        // Numeric prerelease parts stay numeric; a numeric part stays older than text.
        AssertEqual(true, DahliaAppVersion.Compare("1.0.0-2", "1.0.0-10") < 0, "numeric prerelease parts compare as numbers");
        AssertEqual(true, DahliaAppVersion.Compare("1.0.0-1", "1.0.0-alpha") < 0, "numeric prerelease is older than text");
    }

    private static void TestsVersionEpoch()
    {
        AssertEqual(true, DahliaAppVersion.IsPreResetLineVersion("0.12.2-beta.9"), "0.12 line is pre-reset");
        AssertEqual(true, DahliaAppVersion.IsPreResetLineVersion("0.9.0"), "0.9 line is pre-reset");
        AssertEqual(true, DahliaAppVersion.IsPreResetLineVersion("0.8.0"), "0.8 line is pre-reset");
        AssertEqual(false, DahliaAppVersion.IsPreResetLineVersion("0.0.1-beta.1"), "reset generation is not pre-reset");
        AssertEqual(false, DahliaAppVersion.IsPreResetLineVersion("0.1.0"), "post-reset growth is not pre-reset");
        AssertEqual(false, DahliaAppVersion.IsPreResetLineVersion("0.6.0-alpha.1"), "other lanes are not pre-reset");
        AssertEqual(false, DahliaAppVersion.IsPreResetLineVersion("not a version"), "garbage is not pre-reset");
        AssertEqual(false, DahliaAppVersion.IsPreResetLineVersion(null), "missing is not pre-reset");

        // A stale pre-reset marker or feed must never drag a reset install backwards.
        AssertEqual(false, DahliaAppVersion.IsUpdateAvailable("0.12.2-beta.27", "0.0.1-beta.1"), "old line never replaces the reset generation");
        AssertEqual(false, DahliaAppVersion.IsUpdateAvailable("0.12.2-beta.27", "0.1.0"), "old line never replaces post-reset growth");
        AssertEqual(true, DahliaAppVersion.IsUpdateAvailable("0.0.1-beta.1", "0.9.0"), "reset generation replaces a 0.9 install");
        AssertEqual(true, DahliaAppVersion.IsUpdateAvailable("0.1.0", "0.12.0"), "post-reset growth replaces the old line");
        AssertEqual(true, DahliaAppVersion.IsUpdateAvailable("0.1.1", "0.1.0"), "post-reset growth increases normally");
        AssertEqual(false, DahliaAppVersion.IsUpdateAvailable("0.0.5", "0.1.0"), "older reset generation is not an update");
        AssertEqual(false, DahliaAppVersion.IsUpdateAvailable("0.9.0", "garbage"), "unknown running version never updates");
    }

    private static void TestsAtomExtraction()
    {
        const string atom = """
            <?xml version="1.0"?>
            <feed>
              <entry><link rel="alternate" type="text/html" href="https://github.com/AleytiaFairlight/Dahlia-avatar/releases/tag/v0.12.2-beta.28"/></entry>
              <entry><link rel="alternate" type="text/html" href="https://github.com/AleytiaFairlight/Dahlia-avatar/releases/tag/v0.12.2-beta.28"/></entry>
              <entry><link rel="alternate" type="text/html" href="https://github.com/AleytiaFairlight/Dahlia-avatar/releases/tag/v0.12.2-beta.27?x=1&amp;y=2"/></entry>
              <entry><id>tag:github.com,2008:Repository/963495975/v0.12.2-beta.9</id></entry>
              <entry><link rel="alternate" type="text/html" href="https://github.com/AleytiaFairlight/Dahlia-avatar/releases"/></entry>
              <entry><link rel="alternate" type="text/html" href="https://github.com/AleytiaFairlight/other/releases/tag/v1.0.0"/></entry>
            </feed>
            """;
        var tags = DahliaUpdateFeed.ExtractReleaseTagsFromAtom(atom);
        AssertEqual("v0.12.2-beta.28,v0.12.2-beta.27", string.Join(',', tags), "atom yields unique ordered release tags");
        AssertEqual(0, DahliaUpdateFeed.ExtractReleaseTagsFromAtom(string.Empty).Count, "empty atom yields no tags");
        AssertEqual(0, DahliaUpdateFeed.ExtractReleaseTagsFromAtom("<feed></feed>").Count, "tagless atom yields no tags");
    }

    private static void TestsFeedOrigin()
    {
        const string tag = "v0.12.2-beta.27";
        const string fallback = "https://github.com/AleytiaFairlight/Dahlia-avatar/releases/download/v0.12.2-beta.27";
        var releases = new List<DahliaServerRelease>
        {
            new(tag, false, true, [new("kirie-latest-x64.json", "http://dahlia.aleytia.moe/api/v1/dahlia/releases/download/v0.12.2-beta.27/kirie-latest-x64.json")]),
        };
        AssertEqual(fallback, DahliaUpdateFeed.FeedUrlForRelease(releases, tag, "kirie-latest-x64.json", fallback), "wrong scheme falls back to GitHub");

        var ported = new List<DahliaServerRelease>
        {
            new(tag, false, true, [new("kirie-latest-x64.json", "https://dahlia.aleytia.moe:8443/api/v1/dahlia/releases/download/v0.12.2-beta.27/kirie-latest-x64.json")]),
        };
        AssertEqual(fallback, DahliaUpdateFeed.FeedUrlForRelease(ported, tag, "kirie-latest-x64.json", fallback), "wrong port falls back to GitHub");
    }

    private static void TestsCleanupEpoch()
    {
        var names = new[]
        {
            "Dahlia-Kirie-0.12.2-beta.27-windows-x64-setup.exe",
            "Dahlia-Kirie-0.12.1-windows-x64.zip",
            "Dahlia-Kirie-0.0.0-windows-x64-setup.exe",
            "Dahlia-Kirie-0.0.1-beta.1-windows-x64-setup.exe",
            "Dahlia-Kirie-0.0.2-beta.1-windows-x64-setup.exe",
        };
        var old = DahliaUpdateCleanup.OldReleaseFiles(names, "0.0.1-beta.1");
        AssertEqual(
            "Dahlia-Kirie-0.12.2-beta.27-windows-x64-setup.exe,Dahlia-Kirie-0.12.1-windows-x64.zip,Dahlia-Kirie-0.0.0-windows-x64-setup.exe",
            string.Join(',', old),
            "post-reset host cleans the replaced line too");
    }

    private static void TestsPendingInstallSweep()
    {
        var home = Path.Combine(Path.GetTempPath(), $"dahlia-sweep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        try
        {
            File.WriteAllText(Path.Combine(home, "keep.exe"), "live");
            File.WriteAllText(Path.Combine(home, "orphan.exe"), "stale");
            File.WriteAllText(Path.Combine(home, DahliaPendingInstallIO.MarkerFileName), "{}");
            var removed = DahliaPendingInstallIO.SweepUnknownFiles(home, ["keep.exe"]);
            AssertEqual("orphan.exe", string.Join(',', removed), "sweep removes only orphans");
            AssertEqual(true, File.Exists(Path.Combine(home, "keep.exe")), "sweep keeps listed files");
            AssertEqual(true, File.Exists(Path.Combine(home, DahliaPendingInstallIO.MarkerFileName)), "sweep keeps the marker");
            AssertEqual(0, DahliaPendingInstallIO.SweepUnknownFiles(Path.Combine(home, "missing"), []).Count, "sweep of a missing folder removes nothing");
        }
        finally
        {
            Directory.Delete(home, true);
        }

        // A marker that names outside the folder never deletes outside it.
        var staging = Path.Combine(Path.GetTempPath(), $"dahlia-staging-{Guid.NewGuid():N}");
        var outside = Path.Combine(Path.GetTempPath(), $"dahlia-outside-{Guid.NewGuid():N}.txt");
        Directory.CreateDirectory(staging);
        File.WriteAllText(outside, "precious");
        File.WriteAllText(Path.Combine(staging, "decoy.exe"), "stale");
        try
        {
            DahliaPendingInstallIO.Cleanup(staging, new DahliaPendingInstall("0.9.0", ["../" + Path.GetFileName(outside)]));
            AssertEqual(true, File.Exists(outside), "cleanup never escapes the folder");
            var swept = DahliaPendingInstallIO.SweepUnknownFiles(staging, ["../" + Path.GetFileName(outside)]);
            AssertEqual("decoy.exe", string.Join(',', swept), "sweep skips escaping keep names but cleans inside");
            AssertEqual(true, File.Exists(outside), "sweep never escapes the folder");
        }
        finally
        {
            Directory.Delete(staging, true);
            File.Delete(outside);
        }
    }

    private static void TestsManifestNames()
    {
        using var payload = JsonDocument.Parse("""
            {"version":"0.9.0+ci.1","files":[
              {"name":"Dahlia-Kirie-0.9.0-windows-x64-setup.exe","url":"https://example.test/setup.exe","sha512":"abc"},
              {"name":"../evil.exe","url":"https://example.test/evil.exe"},
              {"name":"sub/dir.exe","url":"https://example.test/dir.exe"},
              {"name":"..","url":"https://example.test/dotdot"},
              {"name":"C:evil.exe","url":"https://example.test/drive.exe"},
              {"name":"","url":"https://example.test/empty.exe"},
              {"name":"nourl.exe"}]}
            """);
        var manifest = DahliaUpdateManifest.Parse(payload.RootElement, "https://example.test/manifest");
        AssertEqual("0.9.0+ci.1", manifest.Version, "manifest keeps a build-metadata version");
        AssertEqual("Dahlia-Kirie-0.9.0-windows-x64-setup.exe", string.Join(',', manifest.Files.Select(file => file.Name)), "manifest drops escaping names");

        using var allBad = JsonDocument.Parse("""
            {"version":"0.9.0","files":[{"name":"../evil.exe","url":"https://example.test/evil.exe"}]}
            """);
        try
        {
            DahliaUpdateManifest.Parse(allBad.RootElement, "https://example.test/manifest");
            throw new InvalidOperationException("Expected manifest parsing to reject an all-escaping file list.");
        }
        catch (InvalidDataException)
        {
        }
    }

    private static void TestsStartupInstall()
    {
        // The host kicks one check after Start (wired in Main); Start itself stays quiet.
        var quiet = new FakeDahliaUpdateSource();
        using (var updates = new DahliaAutoUpdate(quiet, () => 0.0))
        {
            updates.Start();
            AssertEqual(0, quiet.CheckCalls, "start itself never checks");
        }

        // An update downloaded from the initial check installs at once when enabled.
        var staged = new FakeDahliaUpdateSource();
        using (var updates = new DahliaAutoUpdate(staged, () => 0.0, new DahliaAutoUpdateOptions
        {
            ShouldInstallAtStartup = () => true,
        }))
        {
            updates.Start();
            staged.Emit(DahliaUpdateStatus.Available, new DahliaUpdateInfo("0.12.2-beta.28"));
            AssertEqual(1, staged.DownloadCalls, "available release downloads at once");
            staged.Emit(DahliaUpdateStatus.Downloaded, new DahliaUpdateInfo("0.12.2-beta.28"));
            AssertEqual(1, staged.InstallCalls, "startup download installs at once");
            staged.Emit(DahliaUpdateStatus.Downloaded, new DahliaUpdateInfo("0.12.2-beta.28"));
            AssertEqual(1, staged.InstallCalls, "startup install runs once");
        }

        // Without the opt-in the startup window only disarms: idle and quit own installs.
        var idle = new FakeDahliaUpdateSource();
        using (var updates = new DahliaAutoUpdate(idle, () => 0.0))
        {
            updates.Start();
            updates.PollForInstall();
            idle.Emit(DahliaUpdateStatus.Downloaded, new DahliaUpdateInfo("0.12.2-beta.28"));
            AssertEqual(0, idle.InstallCalls, "opt-out never installs at startup");
            AssertEqual(true, updates.InstallOnQuitIfReady(), "quit still installs the download");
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
