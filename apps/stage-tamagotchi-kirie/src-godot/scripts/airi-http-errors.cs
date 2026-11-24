/// <summary>
/// Unified HTTP error shape for AIRI local HTTP server modules.
///
/// Port of Electron's <c>src/main/services/airi/http-server/errors/index.ts</c>
/// (<c>HttpError</c>, <c>toH3HttpError</c>, <c>defaultHttpMessage</c>): the same
/// status/code/reason/details/expose metadata and the same per-status default
/// messages. h3's <c>HTTPError</c> transport has no host equivalent, so
/// <see cref="ClientMessage"/> replaces <c>toH3HttpError</c>: route handlers
/// write that text with <see cref="Status"/> instead of throwing an h3 error.
/// </summary>
internal sealed class AiriHttpError : Exception
{
    public int Status { get; }
    public string Code { get; }
    public string? Reason { get; }
    public object? Details { get; }
    public bool Expose { get; }

    public AiriHttpError(
        int status,
        string code,
        string message,
        string? reason = null,
        object? details = null,
        bool expose = false)
        : base(message)
    {
        Status = status;
        Code = code;
        Reason = reason;
        Details = details;
        Expose = expose;
    }

    /// <summary>
    /// Message safe to send to clients: ours when the error is exposed,
    /// otherwise the status default (mirrors <c>toH3HttpError</c>).
    /// </summary>
    public string ClientMessage => Expose ? Message : DefaultHttpMessage(Status);

    /// <summary>Client-safe default message per status.</summary>
    public static string DefaultHttpMessage(int status)
    {
        if (status == 400)
        {
            return "Bad Request";
        }

        if (status == 401)
        {
            return "Unauthorized";
        }

        if (status == 403)
        {
            return "Forbidden";
        }

        if (status == 404)
        {
            return "Not Found";
        }

        if (status >= 500)
        {
            return "Internal Server Error";
        }

        return "Request Failed";
    }
}
