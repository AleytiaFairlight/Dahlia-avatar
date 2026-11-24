/// <summary>
/// One persisted JSON config file under the host user-data directory.
///
/// Port of Electron's <c>src/main/libs/electron/persistence.ts</c>
/// (<c>createConfig</c>). Each config binds to the user-data root it first
/// resolves (a later root change does not move where it reads or writes),
/// validates what it reads, and keeps the validated value in memory:
/// <c>Setup</c> reads once, <c>Get</c> returns the memory value, and
/// <c>Update</c> stores the new value and saves it through a uniquely named
/// temporary file plus rename, so two overlapping saves never share one
/// temporary path (see the concurrent-rename fix in Electron's
/// <c>persistence.test.ts</c>).
///
/// Differences from Electron, all documented at the call site:
/// <list type="bullet">
/// <item>Validation is a caller-supplied <c>parse</c> function returning the
/// value or an issue string, instead of a valibot schema. Typed factories
/// over this class live in <c>kirie-app-config.cs</c>.</item>
/// <item>No <c>persistenceMap</c> is shared between instances: one instance
/// owns one file, which is all the Kirie host needs.</item>
/// <item>Healing (backup to <c>.bak</c>, rewrite the default) happens
/// synchronously inside <c>Setup</c> instead of in a background promise, so
/// <c>Healed</c> is already settled when diagnostics are read.</item>
/// <item>Saves write through immediately instead of through a 250ms
/// throttle: host config updates are rare (settings UI, update lane), and an
/// immediate write survives a crash right after the change.</item>
/// </list>
/// </summary>
internal enum KirieConfigStatus
{
    Ok,
    Missing,
    Invalid,
    ReadError,
}

/// <summary>How one config read went, mirroring Electron's config diagnostics.</summary>
internal sealed record KirieConfigDiagnostics<T>(
    KirieConfigStatus Status,
    string Path,
    IReadOnlyList<string>? Issues,
    Exception? Error,
    string? Raw,
    bool Healed,
    T? Value);

/// <summary>One JSON config file: <c>{namespace}-{filename}</c> under the user-data root.</summary>
internal sealed class KiriePersistedConfig<T> where T : class
{
    private readonly string _namespace;
    private readonly string _filename;
    private readonly Func<string> _userDataDir;
    private readonly Func<T> _createDefault;
    private readonly Func<string, (T? Value, string? Issue)> _parse;
    private readonly Func<T, string> _serialize;
    private readonly Action<string>? _onError;
    private readonly object _gate = new();
    private string? _resolvedPath;
    private T? _value;
    private KirieConfigDiagnostics<T>? _diagnostics;

    public KiriePersistedConfig(
        string @namespace,
        string filename,
        Func<string> userDataDir,
        Func<T> createDefault,
        Func<string, (T? Value, string? Issue)> parse,
        Func<T, string> serialize,
        Action<string>? onError = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);
        ArgumentException.ThrowIfNullOrWhiteSpace(filename);
        _namespace = @namespace;
        _filename = filename;
        _userDataDir = userDataDir ?? throw new ArgumentNullException(nameof(userDataDir));
        _createDefault = createDefault ?? throw new ArgumentNullException(nameof(createDefault));
        _parse = parse ?? throw new ArgumentNullException(nameof(parse));
        _serialize = serialize ?? throw new ArgumentNullException(nameof(serialize));
        _onError = onError;
    }

    /// <summary>
    /// Reads the file once (missing file: the default; invalid or unreadable
    /// file: the default after an auto-heal attempt) and remembers the value.
    /// </summary>
    public KirieConfigDiagnostics<T> Setup()
    {
        lock (_gate)
        {
            var path = ConfigPathLocked();
            if (!File.Exists(path))
            {
                return RecordLocked(new KirieConfigDiagnostics<T>(
                    KirieConfigStatus.Missing, path, null, null, null, false, _createDefault()));
            }

            string raw;
            try
            {
                raw = File.ReadAllText(path);
            }
            catch (Exception error)
            {
                return RecordLocked(new KirieConfigDiagnostics<T>(
                    KirieConfigStatus.ReadError, path, null, error, null, false, _createDefault()));
            }

            var (value, issue) = TryParse(raw);
            if (value is not null)
            {
                return RecordLocked(new KirieConfigDiagnostics<T>(
                    KirieConfigStatus.Ok, path, null, null, null, false, value));
            }

            var healed = WriteHealingFileLocked(path, _createDefault());
            return RecordLocked(new KirieConfigDiagnostics<T>(
                KirieConfigStatus.Invalid, path,
                issue is null ? null : new[] { issue },
                null, raw, healed, _createDefault()));
        }
    }

    /// <summary>Returns the value <see cref="Setup"/> read or <see cref="Update"/> stored.</summary>
    public T? Get()
    {
        lock (_gate)
        {
            return _value;
        }
    }

    /// <summary>Stores the value in memory and saves it to the file. Never throws.</summary>
    public void Update(T newData)
    {
        ArgumentNullException.ThrowIfNull(newData);
        lock (_gate)
        {
            _value = newData;
            SaveLocked();
        }
    }

    /// <summary>Returns the diagnostics from the last <see cref="Setup"/>, if any.</summary>
    public KirieConfigDiagnostics<T>? GetDiagnostics()
    {
        lock (_gate)
        {
            return _diagnostics;
        }
    }

    private string ConfigPathLocked()
    {
        return _resolvedPath ??= Path.Combine(_userDataDir(), $"{_namespace}-{_filename}");
    }

    private KirieConfigDiagnostics<T> RecordLocked(KirieConfigDiagnostics<T> diagnostics)
    {
        _diagnostics = diagnostics;
        _value = diagnostics.Value;
        return diagnostics;
    }

    private (T? Value, string? Issue) TryParse(string raw)
    {
        try
        {
            return _parse(raw);
        }
        catch (Exception error)
        {
            return (null, error.Message);
        }
    }

    private void SaveLocked()
    {
        try
        {
            var path = ConfigPathLocked();
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? string.Empty);
            if (_value is null)
            {
                return;
            }

            // Unique temporary path per save: an overlapping save renames a
            // different file, so no rename fails with ENOENT.
            var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmpPath, _serialize(_value));
            File.Move(tmpPath, path, overwrite: true);
        }
        catch (Exception error)
        {
            _onError?.Invoke($"Failed to save config: {error.Message}");
        }
    }

    private bool WriteHealingFileLocked(string path, T fallback)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? string.Empty);
            if (File.Exists(path))
            {
                try
                {
                    File.Copy(path, $"{path}.bak", overwrite: true);
                }
                catch
                {
                    // The backup is best effort; the healed file matters.
                }
            }

            File.WriteAllText(path, _serialize(fallback));
            return true;
        }
        catch (Exception error)
        {
            _onError?.Invoke($"Failed to heal config: {error.Message}");
            return false;
        }
    }
}
