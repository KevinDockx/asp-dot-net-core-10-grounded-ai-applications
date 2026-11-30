using Microsoft.Extensions.AI;
using Morrowfield.Retrieval;

namespace Morrowfield.Assistant.Grounding;

public enum AnswerOutcome
{
    /// <summary>Retrieval and context building ran, and generation was skipped on request.</summary>
    EvidenceOnly,

    /// <summary>The model answered from the supplied sources.</summary>
    Answered,

    /// <summary>No usable evidence, so nothing was generated and nothing is cited.</summary>
    InsufficientEvidence
}

/// <summary>
/// The outcome of one grounded request, with what is needed to display and diagnose it.
/// </summary>
public sealed record GroundedAnswer
{
    public required AnswerOutcome Outcome { get; init; }

    public required RetrievalResult Retrieval { get; init; }

    public required EvidenceSet Evidence { get; init; }

    /// <summary>The messages the model would receive, shown only when generation is skipped on request.</summary>
    public string? ContextPreview { get; init; }

    public string? Text { get; init; }

    public IReadOnlyList<Citation> Citations { get; init; } = [];

    public int RejectedMarkerCount { get; init; }

    public TimeSpan? ModelLatency { get; init; }

    public long? InputTokenCount { get; init; }

    public long? OutputTokenCount { get; init; }

    public string RequestId => Retrieval.RequestId;

    public static GroundedAnswer EvidenceOnly(RetrievalResult retrieval, EvidenceSet evidence, string contextPreview) =>
        new() { Outcome = AnswerOutcome.EvidenceOnly, Retrieval = retrieval, Evidence = evidence, ContextPreview = contextPreview };

    public static GroundedAnswer InsufficientEvidence(RetrievalResult retrieval, EvidenceSet evidence) =>
        new() { Outcome = AnswerOutcome.InsufficientEvidence, Retrieval = retrieval, Evidence = evidence };

    public static GroundedAnswer Answered(
        RetrievalResult retrieval,
        EvidenceSet evidence,
        string text,
        CitationResolution citations,
        TimeSpan modelLatency,
        UsageDetails? usage) =>
        new()
        {
            Outcome = AnswerOutcome.Answered,
            Retrieval = retrieval,
            Evidence = evidence,
            Text = text,
            Citations = citations.Citations,
            RejectedMarkerCount = citations.RejectedMarkerCount,
            ModelLatency = modelLatency,
            InputTokenCount = usage?.InputTokenCount,
            OutputTokenCount = usage?.OutputTokenCount
        };
}
