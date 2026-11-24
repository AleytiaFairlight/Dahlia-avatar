/// <summary>
/// Renderer correlation plus the independently observed host source for one
/// computer-use invocation. The session and turn remain routing labels, not
/// authenticated accounts.
///
/// Port of Electron's
/// <c>src/main/services/airi/computer-use/attribution.ts</c>.
/// Kirie difference: the trusted source is the host's single local renderer
/// connection id (an int assigned by the host options), not an Electron
/// <c>WebContents</c> id observed on the IPC event.
/// </summary>
internal sealed record ComputerUseAttribution(
    string SessionId,
    string? TurnId,
    string? ToolCallId,
    int? SenderId);

/// <summary>
/// Validates one incoming attribution payload. Fails closed: a missing,
/// empty, or NUL-containing session id throws, and no fake or default
/// fallback is generated. Mirrors <c>validateAttribution</c>.
/// </summary>
internal static class ComputerUseAttributionValidation
{
    public static ComputerUseAttribution Validate(
        string? sessionId,
        string? turnId,
        string? toolCallId,
        int? trustedSenderId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Contains('\0'))
        {
            throw new InvalidOperationException("Invalid invocation attribution: sessionId must be a non-empty string.");
        }

        return new ComputerUseAttribution(
            sessionId.Trim(),
            NormalizeOptional(turnId, "turnId"),
            NormalizeOptional(toolCallId, "toolCallId"),
            trustedSenderId);
    }

    private static string? NormalizeOptional(string? value, string field)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length == 0 || string.IsNullOrWhiteSpace(value) || value.Contains('\0'))
        {
            throw new InvalidOperationException($"Invalid invocation attribution: {field} must be a non-empty string.");
        }

        return value.Trim();
    }
}
