using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Assistant.Configuration;

/// <summary>
/// The evidence rule and the bounds on the context the chat model receives.
/// </summary>
public sealed class GroundingOptions
{
    public const string SectionName = "Grounding";

    /// <summary>
    /// The lowest semantic reranker score a record needs to count as usable evidence.
    /// </summary>
    /// <remarks>
    /// Hybrid and vector search always return their nearest neighbours, so a non-empty result is not
    /// evidence by itself. Azure AI Search documents a reranker score of 2.0 as somewhat relevant.
    /// Score distributions can vary slightly between runs, so the threshold is deliberately coarse.
    /// </remarks>
    [Range(0.0, 4.0)]
    public double MinimumRerankerScore { get; set; } = 2.0;

    /// <summary>
    /// The most records that become sources for one answer.
    /// </summary>
    [Range(1, 10)]
    public int MaxSources { get; set; } = 5;

    /// <summary>
    /// The most source text, in characters, that one answer's context can hold.
    /// </summary>
    [Range(1000, 20000)]
    public int MaxContextCharacters { get; set; } = 8000;
}
