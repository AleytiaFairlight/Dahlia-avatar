/// <summary>
/// Review stage for one Auto consultation. Mirrors
/// <c>AutoApprovalReviewStage</c>: the fast stage replies with one word,
/// the thinking stage writes a verdict line.
/// </summary>
internal enum ComputerUseAutoReviewStage
{
    Fast,
    Thinking,
}

/// <summary>
/// One reviewer answer. Mirrors <c>AutoApprovalReviewResult</c>:
/// <c>Decision</c> is <c>allow</c> or <c>refuse</c>, <c>ReasonCode</c> is
/// <c>model_allow</c>, <c>model_refuse</c>, <c>parse_error</c>, or
/// <c>unavailable</c>.
/// </summary>
internal sealed record ComputerUseAutoReviewOutcome(
    string Decision,
    string ReasonCode,
    bool HasUserTranscript,
    string? Detail);

/// <summary>One review request handed to the reviewer. Mirrors <c>AutoApprovalReviewRequest</c>.</summary>
internal sealed record ComputerUseAutoReviewRequest(
    string SessionId,
    ComputerUseAutoReviewStage Stage,
    ComputerUseAutoCard Card);

/// <summary>
/// The consultation verdict. <c>Proceed</c> runs the frozen operation;
/// anything else refuses or fails closed. Mirrors
/// <c>AutoReviewVerdict</c>.
/// </summary>
internal sealed record ComputerUseAutoReviewVerdict(
    bool Proceed,
    string Reason,
    ComputerUseAutoReviewStage? Stage,
    string? ReasonCode,
    string? Detail);

/// <summary>
/// One Auto review consultation: a cage <c>review</c> decision plus the
/// cache, session, and reviewer wiring. Mirrors
/// <c>AutoReviewConsultation</c> from
/// <c>computer-use/auto-review.ts</c>.
///
/// Kirie difference: the reviewer delegate is supplied by the host
/// service (which forwards to the renderer's review invoke). A missing
/// reviewer refuses once and leaves the cache unchanged. Cards are
/// expected sanitized by the caller; the shared TS transcript builder
/// (<c>src/shared/auto-approval-review.ts</c>) is renderer-owned and
/// outside this port's scope.
/// </summary>
internal sealed class ComputerUseAutoReviewConsultation
{
    public required ComputerUseAutoDecision Decision { get; init; }
    public required string SessionId { get; init; }

    /// <summary>
    /// Turn and prepared action owning this review. The cache key adds the
    /// card; without this scope the consultation skips the cache.
    /// </summary>
    public string? CacheScope { get; init; }

    /// <summary>Host override for both stage deadlines.</summary>
    public int? TimeoutMs { get; init; }

    /// <summary>Deadline for the fast stage.</summary>
    public int? FastTimeoutMs { get; init; }

    /// <summary>Deadline for the thinking stage.</summary>
    public int? ThinkingTimeoutMs { get; init; }

    public required Func<string, string?> CacheGet { get; init; }
    public required Action<string, string> CacheSet { get; init; }

    /// <summary>
    /// Runs one stage in the renderer. A missing function refuses once and
    /// leaves the cache unchanged.
    /// </summary>
    public Func<ComputerUseAutoReviewRequest, CancellationToken, Task<ComputerUseAutoReviewOutcome>>? Review { get; init; }

    /// <summary>Optional sink for reviewer diagnostics (parse errors, unavailable reviewer).</summary>
    public Action<string>? Logger { get; init; }
}

/// <summary>
/// Applies one cage decision. A model runs only for a new review card
/// inside the current turn. A model allow or refuse is cached for that
/// turn. A timeout, a parse failure, or a missing reviewer leaves the
/// cache unchanged. A model allow requires user text in the excerpt.
/// Thinking runs only after fast returns a model refusal with user text.
///
/// Port of <c>consultAuto</c>.
/// </summary>
internal static class ComputerUseAutoReview
{
    /// <summary>Fast review deadline. A model refusal can still continue into thinking.</summary>
    public const int FastTimeoutMs = 6_000;

    /// <summary>Thinking review deadline. The two stages together stay under 18 seconds.</summary>
    public const int ThinkingTimeoutMs = 12_000;

    public static async Task<ComputerUseAutoReviewVerdict> ConsultAsync(ComputerUseAutoReviewConsultation input, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var signal = linked.Token;

        if (input.Decision.Outcome == "allow")
        {
            return new ComputerUseAutoReviewVerdict(true, input.Decision.Reason, null, null, null);
        }

        if (input.Decision.Outcome == "refuse")
        {
            return new ComputerUseAutoReviewVerdict(false, input.Decision.Reason, null, null, null);
        }

        if (signal.IsCancellationRequested)
        {
            return new ComputerUseAutoReviewVerdict(false, "Auto approval ended before review.", null, null, null);
        }

        var card = input.Decision.Card!;
        var cardKey = ComputerUseAutoPolicy.CardJson(card);
        if (ComputerUseAutoPolicy.CardBytes(card) > ComputerUseAutoPolicy.AutoReviewCardMaxBytes)
        {
            return new ComputerUseAutoReviewVerdict(false, "The action card is too long to review.", null, null, null);
        }

        var cacheKey = input.CacheScope is not null ? input.CacheScope + "\0" + cardKey : null;
        if (cacheKey is not null)
        {
            var cached = input.CacheGet(cacheKey);
            if (cached == "allow")
            {
                return new ComputerUseAutoReviewVerdict(true, "A previous review allowed this action.", null, null, null);
            }

            if (cached == "refuse")
            {
                return new ComputerUseAutoReviewVerdict(false, "A previous review refused this action.", null, null, null);
            }
        }

        if (input.Review is null)
        {
            return new ComputerUseAutoReviewVerdict(false, "Auto review could not complete.", null, null, null);
        }

        var fastTimeoutMs = input.FastTimeoutMs ?? input.TimeoutMs ?? FastTimeoutMs;
        var thinkingTimeoutMs = input.ThinkingTimeoutMs ?? input.TimeoutMs ?? ThinkingTimeoutMs;
        var fast = await ReviewStageAsync(input, card, ComputerUseAutoReviewStage.Fast, fastTimeoutMs, signal).ConfigureAwait(false);
        if (fast is null)
        {
            return new ComputerUseAutoReviewVerdict(false, "Auto approval ended before review.", null, null, null);
        }

        if (fast == FailedSentinel)
        {
            return FailClosed(ComputerUseAutoReviewStage.Fast);
        }

        var fastVerdict = ModelVerdict(fast);
        if (fastVerdict is null)
        {
            LogReview(input, fast);
            return FailFromOutcome(fast);
        }

        if (fastVerdict == "allow" && !fast.HasUserTranscript)
        {
            return FailClosed(ComputerUseAutoReviewStage.Fast);
        }

        if (fastVerdict == "allow")
        {
            return StoreVerdict(input, cacheKey, "allow", fast, ComputerUseAutoReviewStage.Fast, signal);
        }

        if (!fast.HasUserTranscript)
        {
            return StoreVerdict(input, cacheKey, "refuse", fast, ComputerUseAutoReviewStage.Fast, signal);
        }

        var thinking = await ReviewStageAsync(input, card, ComputerUseAutoReviewStage.Thinking, thinkingTimeoutMs, signal).ConfigureAwait(false);
        if (thinking is null)
        {
            return new ComputerUseAutoReviewVerdict(false, "Auto approval ended before review.", null, null, null);
        }

        if (thinking == FailedSentinel)
        {
            return FailClosed(ComputerUseAutoReviewStage.Thinking);
        }

        var thinkingVerdict = ModelVerdict(thinking);
        if (thinkingVerdict is null)
        {
            LogReview(input, thinking);
            return FailFromOutcome(thinking);
        }

        return StoreVerdict(input, cacheKey, thinkingVerdict, thinking, ComputerUseAutoReviewStage.Thinking, signal);
    }

    private static readonly ComputerUseAutoReviewOutcome FailedSentinel = new("failed", "unavailable", false, null);

    private static async Task<ComputerUseAutoReviewOutcome?> ReviewStageAsync(
        ComputerUseAutoReviewConsultation input,
        ComputerUseAutoCard card,
        ComputerUseAutoReviewStage stage,
        int timeoutMs,
        CancellationToken signal)
    {
        try
        {
            using var timeout = new CancellationTokenSource(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(signal, timeout.Token);
            var request = new ComputerUseAutoReviewRequest(input.SessionId, stage, card);
            return await input.Review!(request, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            return signal.IsCancellationRequested ? null : FailedSentinel;
        }
    }

    private static string? ModelVerdict(ComputerUseAutoReviewOutcome outcome)
    {
        if (outcome.ReasonCode == "model_allow" && outcome.Decision == "allow")
        {
            return "allow";
        }

        if (outcome.ReasonCode == "model_refuse" && outcome.Decision == "refuse")
        {
            return "refuse";
        }

        return null;
    }

    private static ComputerUseAutoReviewVerdict StoreVerdict(
        ComputerUseAutoReviewConsultation input,
        string? cacheKey,
        string verdict,
        ComputerUseAutoReviewOutcome outcome,
        ComputerUseAutoReviewStage stage,
        CancellationToken signal)
    {
        if (signal.IsCancellationRequested)
        {
            return new ComputerUseAutoReviewVerdict(false, "Auto approval ended before review.", null, null, null);
        }

        LogReview(input, outcome);
        if (cacheKey is not null)
        {
            input.CacheSet(cacheKey, verdict);
        }

        return verdict == "allow"
            ? new ComputerUseAutoReviewVerdict(true, "Auto review allowed this action.", stage, outcome.ReasonCode, outcome.Detail)
            : new ComputerUseAutoReviewVerdict(false, "Auto review refused this action.", stage, outcome.ReasonCode, outcome.Detail);
    }

    private static ComputerUseAutoReviewVerdict FailClosed(ComputerUseAutoReviewStage stage)
    {
        return new ComputerUseAutoReviewVerdict(false, "Auto review could not complete.", stage, null, null);
    }

    private static ComputerUseAutoReviewVerdict FailFromOutcome(ComputerUseAutoReviewOutcome outcome)
    {
        return new ComputerUseAutoReviewVerdict(false, "Auto review could not complete.", null, outcome.ReasonCode, outcome.Detail);
    }

    private static void LogReview(ComputerUseAutoReviewConsultation input, ComputerUseAutoReviewOutcome outcome)
    {
        if (outcome.ReasonCode is "parse_error" or "unavailable")
        {
            input.Logger?.Invoke($"[auto-review] {outcome.ReasonCode}");
        }
    }
}
