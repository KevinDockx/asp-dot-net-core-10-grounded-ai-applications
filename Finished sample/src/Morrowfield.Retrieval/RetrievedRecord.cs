namespace Morrowfield.Retrieval;

/// <summary>
/// One retrieved chunk, with everything needed to judge it, authorize it, and cite it.
/// </summary>
/// <remarks>
/// The vector and the content hash are left out. Neither helps a reader or a model, and the vector
/// alone is several kilobytes per record.
/// </remarks>
/// <param name="Rank">The 1-based position in the result.</param>
/// <param name="ChunkId">The stable key of the chunk. It survives reranking unchanged.</param>
/// <param name="DocumentId">The source document.</param>
/// <param name="Title">The document title.</param>
/// <param name="Section">Where the chunk sits in the document.</param>
/// <param name="Content">The chunk text.</param>
/// <param name="PlantId">The plant the content applies to.</param>
/// <param name="DocumentStatus">Whether the content is the current controlled version.</param>
/// <param name="AllowedGroupIds">The groups allowed to see the content. Returned, but not enforced here.</param>
/// <param name="Revision">The source revision.</param>
/// <param name="SourceUri">Where the source lives. Citations are resolved from this trusted value.</param>
/// <param name="Score">The service's relevance score. Its scale depends on the mode, so scores are only comparable within one mode.</param>
/// <param name="RerankerScore">The semantic ranker's score, or <see langword="null"/> without semantic ranking.</param>
public sealed record RetrievedRecord(
    int Rank,
    string ChunkId,
    string DocumentId,
    string Title,
    string Section,
    string Content,
    string PlantId,
    string DocumentStatus,
    IReadOnlyList<string> AllowedGroupIds,
    int Revision,
    string SourceUri,
    double? Score,
    double? RerankerScore);