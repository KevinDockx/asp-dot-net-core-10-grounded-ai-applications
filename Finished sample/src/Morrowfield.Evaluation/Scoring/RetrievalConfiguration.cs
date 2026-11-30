using Morrowfield.Evaluation.Judgments;
using Morrowfield.Retrieval;

namespace Morrowfield.Evaluation.Scoring;

/// <summary>
/// Which prepared index a configuration reads. Both are built from the same corpus snapshot by the
/// same ingestion pipeline and HeaderChunker; only the chunk size limit differs.
/// </summary>
internal enum ChunkingProfile
{
    /// <summary>The production index: one record per section.</summary>
    Structural,

    /// <summary>The split-sections index: a small token limit splits longer sections into fragments.</summary>
    SplitSections
}

/// <summary>
/// A named, prebuilt retrieval configuration, run through the same <see cref="KnowledgeRetriever"/> the
/// assistant uses.
/// </summary>
/// <remarks>
/// Every configuration retrieves hybrid, top 5, and trims to the caller's groups, because authorization
/// is never optional. Only the index, the plant and status filter, and semantic ranking change.
/// </remarks>
internal sealed record RetrievalConfiguration(
    string Name,
    ChunkingProfile Chunking,
    bool PlantAndStatusFilter,
    bool SemanticRanking)
{
    public const string Baseline = "baseline";

    /// <summary>
    /// The named configurations, in the order they're compared. Each one changes one thing from the one
    /// before it, so a difference in the results has one cause.
    /// </summary>
    public static IReadOnlyList<RetrievalConfiguration> All { get; } =
    [
        new(Baseline, ChunkingProfile.SplitSections, PlantAndStatusFilter: false, SemanticRanking: false),
        // Chunking: whole sections from the production index instead of split fragments.
        new("structural-chunking", ChunkingProfile.Structural, PlantAndStatusFilter: false, SemanticRanking: false),
        // Filtering: adds the trusted plant and current-status filter.
        new("complete-filter", ChunkingProfile.Structural, PlantAndStatusFilter: true, SemanticRanking: false),
        // Ranking: adds the semantic ranker, which makes this exactly what the assistant retrieves with.
        new("semantic-ranking", ChunkingProfile.Structural, PlantAndStatusFilter: true, SemanticRanking: true)
    ];

    /// <exception cref="ArgumentException">No configuration has this name.</exception>
    public static RetrievalConfiguration Find(string name) =>
        All.FirstOrDefault(configuration => string.Equals(configuration.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException(
            $"Unknown configuration '{name}'. The configurations are {string.Join(", ", All.Select(configuration => configuration.Name))}.");

    /// <summary>The filtered fields, which name fields, never values.</summary>
    public string FilterDescription => PlantAndStatusFilter ? "plant+status+groups" : "groups";

    /// <summary>
    /// The request for one judged case. The query and the trusted caller context stay separate, exactly
    /// as on the assistant's request path.
    /// </summary>
    public RetrievalRequest CreateRequest(JudgedCase judged) => new()
    {
        QueryText = judged.Query,
        Applicability = PlantAndStatusFilter ? ApplicabilityFilter.ForCurrent(judged.Caller.PlantId) : null,
        Groups = GroupFilter.ForGroups(judged.Caller.Groups),
        Mode = RetrievalMode.Hybrid,
        SemanticRanking = SemanticRanking,
        Top = RetrievalMetrics.Cutoff
    };
}
