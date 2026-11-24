/// <summary>
/// Per-session file logging for the Kirie host process.
///
/// Port of Electron's <c>src/main/app/file-logger.ts</c>: one timestamped
/// log file per session under <c>&lt;userData&gt;/logs</c> named
/// <c>airi-tamagotchi-&lt;timestamp&gt;.log</c>, so concurrent runs never
/// share a file and a session is easy to find. No rotation is needed because
/// the timestamp is unique per session. The caller owns the log hook (in
/// Electron, <c>setGlobalHookPostLog</c>); this class only creates the file
/// and appends to it.
///
/// Relation to <c>DahliaLog</c> (<c>dahlia-logging.cs</c>): that is the
/// host banner log (<c>dahlia-host.log</c>, size-capped with rotation) that
/// must exist before anything else can fail. This is the per-session
/// Electron-parity log file. Either may carry the session; wire one of them
/// (see the snippet in <c>kirie-host-bootstrap.cs</c>).
/// </summary>
internal sealed class KirieFileLoggerHandle : IDisposable
{
    /// <summary>Returned when the log directory or file cannot be created; every call is a no-op.</summary>
    public static readonly KirieFileLoggerHandle Null = new(null, null);

    private readonly object _gate = new();
    private FileStream? _stream;
    private bool _closed;

    private KirieFileLoggerHandle(string? logFilePath, FileStream? stream)
    {
        LogFilePath = logFilePath;
        _stream = stream;
    }

    /// <summary>Path of this session's log file, or null when setup failed.</summary>
    public string? LogFilePath { get; }

    /// <summary>Whether appends reach a real file.</summary>
    public bool HasFile
    {
        get
        {
            lock (_gate)
            {
                return _stream is not null && !_closed;
            }
        }
    }

    internal static KirieFileLoggerHandle Open(string logFilePath, FileStream stream)
    {
        return new KirieFileLoggerHandle(logFilePath, stream);
    }

    /// <summary>Appends one log line, adding the trailing newline when missing. Never throws.</summary>
    public void AppendLog(string content)
    {
        lock (_gate)
        {
            if (_closed || _stream is null)
            {
                return;
            }

            try
            {
                var line = content.EndsWith('\n') ? content : content + "\n";
                var bytes = System.Text.Encoding.UTF8.GetBytes(line);
                _stream.Write(bytes, 0, bytes.Length);
                _stream.Flush();
            }
            catch
            {
                // The log must never break the host.
            }
        }
    }

    /// <summary>Flushes and closes the file. Never throws.</summary>
    public void Close()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            try
            {
                _stream?.Flush();
                _stream?.Dispose();
            }
            catch
            {
                // Shutting down matters more than a flush error.
            }
            finally
            {
                _stream = null;
            }
        }
    }

    public void Dispose()
    {
        Close();
    }
}

internal static class KirieFileLogger
{
    /// <summary>Log file prefix shared with Electron's file logger.</summary>
    public const string LogFilePrefix = "airi-tamagotchi";

    /// <summary>
    /// Builds the session log path:
    /// <c>{logsDir}/airi-tamagotchi-{timestamp}.log</c>.
    /// </summary>
    public static string CreateLogFilePath(string logsDir, long timestamp)
    {
        return Path.Combine(logsDir, $"{LogFilePrefix}-{timestamp}.log");
    }

    /// <summary>
    /// Returns the size of an existing log file, or null when it cannot be read.
    /// </summary>
    public static long? GetLogFileSize(string filePath)
    {
        try
        {
            return new FileInfo(filePath).Length;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Creates the session log file under <c>&lt;userDataDir&gt;/logs</c> and
    /// writes the initialization line. Returns
    /// <see cref="KirieFileLoggerHandle.Null"/> when the directory or file
    /// cannot be created, so callers log to the console only. Never throws.
    /// </summary>
    public static KirieFileLoggerHandle Setup(string userDataDir)
    {
        return SetupAt(userDataDir, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    internal static KirieFileLoggerHandle SetupAt(string userDataDir, long timestamp)
    {
        try
        {
            var logsDir = Path.Combine(userDataDir, "logs");
            Directory.CreateDirectory(logsDir);
            var logFilePath = CreateLogFilePath(logsDir, timestamp);
            var stream = new FileStream(logFilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            var handle = KirieFileLoggerHandle.Open(logFilePath, stream);
            handle.AppendLog($"[FileLogger] Initialized - logging to: {logFilePath}");
            return handle;
        }
        catch
        {
            return KirieFileLoggerHandle.Null;
        }
    }
}
