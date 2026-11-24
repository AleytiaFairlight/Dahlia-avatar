using System.Security.Cryptography;
using System.Text;

/// <summary>Input required to create a cookie-backed static asset session.</summary>
internal sealed record AiriStaticAssetSessionCreateInput(
    string ExtensionId,
    string Version,
    string OwnerSessionId,
    string PathPrefix,
    long TtlMs);

/// <summary>Cookie data returned after creating a static asset session.</summary>
internal sealed record AiriStaticAssetSession(
    string AssetSessionId,
    string CookieName,
    string CookieValue,
    string CookiePath,
    long ExpiresAt);

/// <summary>Request data required to validate a cookie-backed static asset session.</summary>
internal sealed record AiriStaticAssetSessionValidateInput(
    string ExtensionId,
    string Version,
    string AssetSessionId,
    string AssetPath,
    string? CookieValue);

/// <summary>Result of validating a cookie-backed static asset request.</summary>
internal sealed class AiriStaticAssetValidationResult
{
    public bool Ok { get; }
    public AiriStaticAssetSession? Session { get; }
    public AiriHttpError? Error { get; }

    private AiriStaticAssetValidationResult(bool ok, AiriStaticAssetSession? session, AiriHttpError? error)
    {
        Ok = ok;
        Session = session;
        Error = error;
    }

    public static AiriStaticAssetValidationResult Valid(AiriStaticAssetSession session)
    {
        return new AiriStaticAssetValidationResult(true, session, null);
    }

    public static AiriStaticAssetValidationResult Invalid(string code, string reason)
    {
        return new AiriStaticAssetValidationResult(
            false,
            null,
            new AiriHttpError(401, code, "Unauthorized", reason));
    }
}

/// <summary>
/// In-memory cookie-backed session store for extension static assets.
///
/// Port of Electron's
/// <c>src/main/services/airi/http-server/static-assets/session-store.ts</c>
/// (<c>createStaticAssetSessionStore</c>,
/// <c>createStaticAssetSessionCookieName</c>): the same opaque session ids
/// and cookie values (18 random bytes, base64url), the same cookie
/// name/path shape, the same validate/refresh/revoke operations, and the
/// same directory-vs-exact path prefix semantics.
///
/// Differences from Electron:
/// - A lock guards the records: the Kirie host serves requests on pool
///   threads while Electron is single-threaded.
/// - Snapshots are immutable records instead of <c>Object.freeze</c> copies.
/// - Sessions carry no wall-clock besides <c>ExpiresAt</c>; tests inject
///   <c>now</c> the same way.
/// - A negative or zero <c>TtlMs</c> throws
///   <see cref="ArgumentOutOfRangeException"/> (the <c>RangeError</c>
///   equivalent; <c>long</c> cannot be NaN or infinite).
/// </summary>
internal sealed class AiriStaticAssetSessionStore
{
    private sealed class Record
    {
        public required string AssetSessionId { get; init; }
        public required string ExtensionId { get; init; }
        public required string Version { get; init; }
        public required string OwnerSessionId { get; init; }
        public required string PathPrefix { get; init; }
        public required long TtlMs { get; init; }
        public required string CookieName { get; init; }
        public required string CookieValue { get; init; }
        public required string CookiePath { get; init; }
        public long ExpiresAt { get; set; }
    }

    private readonly Dictionary<string, Record> _records = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly Func<long> _now;

    public AiriStaticAssetSessionStore(Func<long>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>Stable cookie name shared by session creation and route validation.</summary>
    public static string CreateCookieName(string assetSessionId)
    {
        return $"airi_extension_asset_session_{assetSessionId}";
    }

    public static string CreateCookiePath(string extensionId, string assetSessionId)
    {
        return $"/_airi/extensions/{Uri.EscapeDataString(extensionId)}/sessions/{Uri.EscapeDataString(assetSessionId)}/ui";
    }

    public AiriStaticAssetSession CreateSession(AiriStaticAssetSessionCreateInput input)
    {
        if (input.TtlMs <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(input),
                "Extension asset session ttlMs must be a finite positive number.");
        }

        var assetSessionId = CreateOpaqueToken();
        var record = new Record
        {
            AssetSessionId = assetSessionId,
            ExtensionId = input.ExtensionId,
            Version = input.Version,
            OwnerSessionId = input.OwnerSessionId,
            PathPrefix = NormalizePathPrefix(input.PathPrefix),
            TtlMs = input.TtlMs,
            CookieName = CreateCookieName(assetSessionId),
            CookieValue = CreateOpaqueToken(),
            CookiePath = CreateCookiePath(input.ExtensionId, assetSessionId),
            ExpiresAt = _now() + input.TtlMs,
        };

        lock (_gate)
        {
            _records[assetSessionId] = record;
        }

        return Snapshot(record);
    }

    public AiriStaticAssetValidationResult ValidateRequest(AiriStaticAssetSessionValidateInput input)
    {
        Record record;
        lock (_gate)
        {
            if (!_records.TryGetValue(input.AssetSessionId, out var found))
            {
                return AiriStaticAssetValidationResult.Invalid(
                    "EXTENSION_ASSET_SESSION_NOT_FOUND",
                    "asset session was not found in session store");
            }

            if (found.ExpiresAt <= _now())
            {
                _records.Remove(input.AssetSessionId);
                return AiriStaticAssetValidationResult.Invalid(
                    "EXTENSION_ASSET_SESSION_EXPIRED",
                    "asset session has expired");
            }

            record = found;
        }

        if (string.IsNullOrEmpty(input.CookieValue))
        {
            return AiriStaticAssetValidationResult.Invalid(
                "EXTENSION_ASSET_COOKIE_MISSING",
                "asset session cookie is missing");
        }

        if (!CookieValuesMatch(record.CookieValue, input.CookieValue))
        {
            return AiriStaticAssetValidationResult.Invalid(
                "EXTENSION_ASSET_COOKIE_MISMATCH",
                "asset session cookie does not match");
        }

        if (!string.Equals(record.ExtensionId, input.ExtensionId, StringComparison.Ordinal))
        {
            return AiriStaticAssetValidationResult.Invalid(
                "EXTENSION_ASSET_EXTENSION_MISMATCH",
                "asset session extensionId does not match request extensionId");
        }

        if (!string.Equals(record.Version, input.Version, StringComparison.Ordinal))
        {
            return AiriStaticAssetValidationResult.Invalid(
                "EXTENSION_ASSET_VERSION_MISMATCH",
                "asset session version does not match request version");
        }

        if (string.IsNullOrWhiteSpace(input.AssetPath))
        {
            return AiriStaticAssetValidationResult.Invalid(
                "EXTENSION_ASSET_PATH_EMPTY",
                "asset path is empty");
        }

        var normalizedAssetPath = NormalizeAssetPath(input.AssetPath);
        if (normalizedAssetPath is null)
        {
            return AiriStaticAssetValidationResult.Invalid(
                "EXTENSION_ASSET_PATH_PREFIX_MISMATCH",
                "asset path is outside allowed prefix");
        }

        if (record.PathPrefix.Length > 0)
        {
            var allowed = record.PathPrefix.EndsWith("/", StringComparison.Ordinal)
                ? normalizedAssetPath.StartsWith(record.PathPrefix, StringComparison.Ordinal)
                : string.Equals(normalizedAssetPath, record.PathPrefix, StringComparison.Ordinal);
            if (!allowed)
            {
                return AiriStaticAssetValidationResult.Invalid(
                    "EXTENSION_ASSET_PATH_PREFIX_MISMATCH",
                    "asset path is outside allowed prefix");
            }
        }

        return AiriStaticAssetValidationResult.Valid(Snapshot(record));
    }

    public AiriStaticAssetSession? RefreshSession(string assetSessionId)
    {
        lock (_gate)
        {
            if (!_records.TryGetValue(assetSessionId, out var record))
            {
                return null;
            }

            if (record.ExpiresAt <= _now())
            {
                _records.Remove(assetSessionId);
                return null;
            }

            record.ExpiresAt = _now() + record.TtlMs;
            return Snapshot(record);
        }
    }

    public AiriStaticAssetSession? RevokeSession(string assetSessionId)
    {
        lock (_gate)
        {
            if (!_records.TryGetValue(assetSessionId, out var record))
            {
                return null;
            }

            _records.Remove(assetSessionId);
            return Snapshot(record);
        }
    }

    public IReadOnlyList<AiriStaticAssetSession> RevokeByOwnerSessionId(string ownerSessionId)
    {
        return RevokeWhere(record => string.Equals(record.OwnerSessionId, ownerSessionId, StringComparison.Ordinal));
    }

    public IReadOnlyList<AiriStaticAssetSession> RevokeByExtensionId(string extensionId)
    {
        return RevokeWhere(record => string.Equals(record.ExtensionId, extensionId, StringComparison.Ordinal));
    }

    public IReadOnlyList<AiriStaticAssetSession> RevokeAll()
    {
        return RevokeWhere(_ => true);
    }

    private IReadOnlyList<AiriStaticAssetSession> RevokeWhere(Func<Record, bool> predicate)
    {
        lock (_gate)
        {
            var revoked = new List<AiriStaticAssetSession>();
            foreach (var (assetSessionId, record) in _records.ToArray())
            {
                if (predicate(record))
                {
                    _records.Remove(assetSessionId);
                    revoked.Add(Snapshot(record));
                }
            }

            return revoked;
        }
    }

    private static string NormalizePathPrefix(string pathPrefix)
    {
        var normalizedInput = pathPrefix.Trim().Replace('\\', '/');
        if (normalizedInput.Length == 0)
        {
            return string.Empty;
        }

        var isDirectoryPrefix = normalizedInput.EndsWith("/", StringComparison.Ordinal);
        var normalized = AiriStaticAssetPaths.NormalizeStaticAssetPath(normalizedInput);
        if (normalized is null)
        {
            throw new ArgumentException(
                "Extension asset session pathPrefix must be empty or a safe plugin asset path.",
                nameof(pathPrefix));
        }

        return isDirectoryPrefix ? normalized + "/" : normalized;
    }

    private static string? NormalizeAssetPath(string assetPath)
    {
        return AiriStaticAssetPaths.NormalizeStaticAssetPath(assetPath.Trim().Replace('\\', '/'));
    }

    private static string CreateOpaqueToken()
    {
        return ToBase64Url(RandomNumberGenerator.GetBytes(18));
    }

    private static string ToBase64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static bool CookieValuesMatch(string expected, string actual)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(actual);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    private static AiriStaticAssetSession Snapshot(Record record)
    {
        return new AiriStaticAssetSession(
            record.AssetSessionId,
            record.CookieName,
            record.CookieValue,
            record.CookiePath,
            record.ExpiresAt);
    }
}
