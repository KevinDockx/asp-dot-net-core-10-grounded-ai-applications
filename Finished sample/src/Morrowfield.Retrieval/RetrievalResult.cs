namespace Morrowfield.Retrieval;

/// <summary>
/// The records one request returned, plus what is needed to observe and reproduce it.
/// </summary>
public sealed record RetrievalResult
{
    /// <summary>A short identifier that ties this result to its log line.</summary>
    public required string RequestId { get; init; }

    public required RetrievalMode Mode { get; init; }

    public required bool SemanticRanking { get; init; }

    public required int Top { get; init; }

    /// <summary>The names of the filtered fields, or empty without a filter.</summary>
    public required IReadOnlyList<string> FilterFields { get; init; }

    /// <summary>The applicability filter as OData, or <see langword="null"/> without a filter.</summary>
    public required string? FilterExpression { get; init; }

    public required IReadOnlyList<RetrievedRecord> Records { get; init; }

    /// <summary>The time spent embedding the query, or <see langword="null"/> in keyword mode, which needs no embedding.</summary>
    public required TimeSpan? EmbeddingLatency { get; init; }

    public required TimeSpan SearchLatency { get; init; }

    public required TimeSpan TotalLatency { get; init; }
}