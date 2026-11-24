using System.Net;

/// <summary>Extension root/version map entry served as static assets.</summary>
internal sealed record AiriStaticAssetManifestEntry(string RootDir, string Version);

/// <summary>
/// Low-level extension static asset transport server.
///
/// Port of Electron's
/// <c>src/main/services/airi/http-server/static-assets/index.ts</c>
/// (<c>createStaticAssetService</c>): the same <c>static-assets</c> server key,
/// the same session create/revoke surface, the same authorize-then-resolve
/// pipeline (extension registration, cookie session, normalized path under
/// <c>ui/</c>, realpath-inside-root file check), and the same lifecycle with
/// a local base URL getter.
///
/// Differences from Electron:
/// - The h3 app plus <c>createH3Server</c> are replaced by
///   <see cref="AiriLocalHttpServer"/> with a per-request handler.
/// - The per-request <c>AsyncLocalStorage</c> manifest cache is replaced by
///   a <see cref="AsyncLocal{T}"/> snapshot: auth and file resolution read
///   the same manifest map for one request, so a manifest swap mid-request
///   cannot mix roots.
/// - The mime fallback is <see cref="AiriStaticAssetMimeTypes"/> plus the
///   same four overrides (Electron's <c>getType</c> default only covers the
///   overrides and leans on h3's mime database for the rest).
/// - A vanished extension root answers 404 <c>NOT_FOUND</c>: Electron's
///   unguarded <c>realpath</c> throws there and h3 answers 500.
/// - Lifecycle notes go to the optional <c>logger</c> (Main passes
///   <c>GD.Print</c>); nothing is logged when it is null.
/// </summary>
internal sealed class AiriStaticAssetService : IAiriServerManager, IDisposable
{
    public string Key => "static-assets";

    private readonly Func<IReadOnlyDictionary<string, AiriStaticAssetManifestEntry>> _getManifestEntries;
    private readonly AiriStaticAssetSessionStore _sessionStore;
    private readonly AiriStaticAssetRouteHandler _route;
    private readonly AiriLocalHttpServer _server;
    private readonly AsyncLocal<IReadOnlyDictionary<string, AiriStaticAssetManifestEntry>?> _manifestForRequest = new();
    private bool _disposed;

    public AiriStaticAssetService(
        Func<IReadOnlyDictionary<string, AiriStaticAssetManifestEntry>> getManifestEntries,
        string host = "127.0.0.1",
        AiriStaticAssetSessionStore? sessionStore = null,
        Func<string, string?>? getType = null,
        Action<string>? logger = null)
    {
        _getManifestEntries = getManifestEntries;
        _sessionStore = sessionStore ?? new AiriStaticAssetSessionStore();
        _route = new AiriStaticAssetRouteHandler(AuthorizeAsync, _sessionStore.RefreshSession, ResolveAssetAsync, getType);
        _server = new AiriLocalHttpServer(HandleRequestAsync, host, 0, logger);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        return _server.StartAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _server.StopAsync().ConfigureAwait(false);
    }

    public string? GetBaseUrl()
    {
        return _server.GetAddress()?.BaseUrl;
    }

    public AiriStaticAssetSession CreateSession(AiriStaticAssetSessionCreateInput input)
    {
        return _sessionStore.CreateSession(input);
    }

    public AiriStaticAssetSession? RevokeSession(string assetSessionId)
    {
        return _sessionStore.RevokeSession(assetSessionId);
    }

    public IReadOnlyList<AiriStaticAssetSession> RevokeByOwnerSessionId(string ownerSessionId)
    {
        return _sessionStore.RevokeByOwnerSessionId(ownerSessionId);
    }

    public IReadOnlyList<AiriStaticAssetSession> RevokeByExtensionId(string extensionId)
    {
        return _sessionStore.RevokeByExtensionId(extensionId);
    }

    public IReadOnlyList<AiriStaticAssetSession> RevokeAll()
    {
        return _sessionStore.RevokeAll();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _server.Dispose();
    }

    private async Task HandleRequestAsync(HttpListenerContext context)
    {
        _manifestForRequest.Value = _getManifestEntries();
        try
        {
            await _route.ServeAsync(context).ConfigureAwait(false);
        }
        finally
        {
            _manifestForRequest.Value = null;
        }
    }

    private IReadOnlyDictionary<string, AiriStaticAssetManifestEntry> CurrentManifest()
    {
        return _manifestForRequest.Value ?? _getManifestEntries();
    }

    private Task<AiriStaticAssetValidationResult> AuthorizeAsync(
        string extensionId,
        string assetSessionId,
        string assetPath,
        string? cookieValue)
    {
        if (!CurrentManifest().TryGetValue(extensionId, out var entry))
        {
            return Task.FromResult(AiriStaticAssetValidationResult.Invalid(
                "EXTENSION_ASSET_EXTENSION_NOT_REGISTERED",
                "extension manifest entry does not exist for requested extensionId"));
        }

        return Task.FromResult(_sessionStore.ValidateRequest(new AiriStaticAssetSessionValidateInput(
            extensionId,
            entry.Version,
            assetSessionId,
            assetPath,
            cookieValue)));
    }

    private Task<AiriStaticAssetResolveResult> ResolveAssetAsync(string extensionId, string assetPath)
    {
        if (!CurrentManifest().TryGetValue(extensionId, out var entry))
        {
            return Task.FromResult(AiriStaticAssetResolveResult.Failed(
                new AiriHttpError(
                    404,
                    "EXTENSION_ASSET_EXTENSION_NOT_FOUND",
                    "Not Found",
                    "extension manifest entry does not exist for requested extensionId")));
        }

        var normalizedAssetPath = AiriStaticAssetPaths.NormalizeStaticAssetPath(assetPath);
        if (normalizedAssetPath is null)
        {
            return Task.FromResult(AiriStaticAssetResolveResult.Failed(
                new AiriHttpError(
                    400,
                    "EXTENSION_ASSET_PATH_INVALID",
                    "Bad Request",
                    "asset path could not be normalized")));
        }

        var fullAssetPath = "ui/" + normalizedAssetPath;
        var filePath = AiriStaticAssetPaths.ResolveStaticAssetFilePath(entry.RootDir, fullAssetPath);
        if (filePath is null)
        {
            // Missing file reads as not found; an existing path that escapes
            // the root reads as a bad request, like Electron's stat probe.
            var candidate = Path.GetFullPath(Path.Combine(
                Path.GetFullPath(entry.RootDir),
                fullAssetPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return Task.FromResult(AiriStaticAssetResolveResult.Failed(
                    new AiriHttpError(
                        404,
                        "EXTENSION_ASSET_NOT_FOUND",
                        "Not Found",
                        "resolved file does not exist")));
            }

            return Task.FromResult(AiriStaticAssetResolveResult.Failed(
                new AiriHttpError(
                    400,
                    "EXTENSION_ASSET_PATH_RESOLVE_FAILED",
                    "Bad Request",
                    "resolved asset path is outside extension root")));
        }

        FileInfo fileInfo;
        bool isDirectory;
        try
        {
            fileInfo = new FileInfo(filePath);
            if (!fileInfo.Exists)
            {
                return Task.FromResult(AiriStaticAssetResolveResult.Failed(
                    new AiriHttpError(
                        404,
                        "EXTENSION_ASSET_NOT_FOUND",
                        "Not Found",
                        "resolved file does not exist")));
            }

            isDirectory = (fileInfo.Attributes & FileAttributes.Directory) != 0;
        }
        catch
        {
            return Task.FromResult(AiriStaticAssetResolveResult.Failed(
                new AiriHttpError(
                    404,
                    "EXTENSION_ASSET_NOT_FOUND",
                    "Not Found",
                    "resolved file does not exist")));
        }

        if (isDirectory)
        {
            return Task.FromResult(AiriStaticAssetResolveResult.Failed(
                new AiriHttpError(
                    404,
                    "EXTENSION_ASSET_NOT_FILE",
                    "Not Found",
                    "resolved path exists but is not a file")));
        }

        return Task.FromResult(AiriStaticAssetResolveResult.Found(
            fileInfo.FullName,
            fileInfo.Length,
            new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero)));
    }
}
