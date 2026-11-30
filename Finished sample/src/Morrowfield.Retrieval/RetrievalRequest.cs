namespace Morrowfield.Retrieval;

/// <summary>
/// One retrieval request. The query text and the trusted applicability values travel separately,
/// so the question can never decide which content applies.
/// </summary>
public sealed record RetrievalRequest
{
    public const int DefaultTop = 5;

    /// <summary>
    /// Retrieved records become evidence for a model later, so the count stays small and bounded.
    /// </summary>
    public const int MaxTop = 10;

    public const int MaxQueryLength = 500;

    /// <summary>
    /// What the user asked. It is searched for, and never used to build a filter.
    /// </summary>
    public required string QueryText { get; init; }

    /// <summary>
    /// Which content applies, from trusted context. <see langword="null"/> means no applicability
    /// filter, which is only meant for diagnostic comparisons.
    /// </summary>
    public ApplicabilityFilter? Applicability { get; init; }

    /// <summary>
    /// The groups the caller belongs to, from trusted claims. <see langword="null"/> means no group
    /// trimming, which only the developer probe uses.
    /// </summary>
    public GroupFilter? Groups { get; init; }

    public RetrievalMode Mode { get; init; } = RetrievalMode.Hybrid;

    /// <summary>
    /// Whether the semantic ranker reranks the hybrid candidates. It adds latency and is billed
    /// separately, so it is an explicit choice.
    /// </summary>
    public bool SemanticRanking { get; init; }

    public int Top { get; init; } = DefaultTop;

    /// <summary>
    /// Rejects a request that should not reach the service.
    /// </summary>
    /// <exception cref="ArgumentException">The request is not valid.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(QueryText))
        {
            throw new ArgumentException("The query text is empty.", nameof(QueryText));
        }

        if (QueryText.Length > MaxQueryLength)
        {
            throw new ArgumentException(
                $"The query text is {QueryText.Length} characters. The limit is {MaxQueryLength}.", nameof(QueryText));
        }

        if (Top is < 1 or > MaxTop)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Top), $"Top is {Top}, but it must be between 1 and {MaxTop}.");
        }

        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(Mode), $"Unknown retrieval mode '{Mode}'.");
        }

        if (SemanticRanking && Mode != RetrievalMode.Hybrid)
        {
            throw new ArgumentException(
                $"Semantic ranking reranks hybrid candidates, so it needs {nameof(RetrievalMode.Hybrid)} mode, not {Mode}.",
                nameof(SemanticRanking));
        }
    }
}