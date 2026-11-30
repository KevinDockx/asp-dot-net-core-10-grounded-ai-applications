using Microsoft.Extensions.DataIngestion;
using Morrowfield.Knowledge;

namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// The names the enricher writes onto a chunk, and the mapping from an enriched chunk onto the
/// <see cref="KnowledgeRecord"/> contract the rest of the application reads.
/// </summary>
/// <remarks>
/// Chunk metadata is an untyped bag, so these names are the only contract between the enricher and
/// the sink. Keeping them in one place is what stops a silent mismatch when the sink is replaced.
/// </remarks>
internal static class KnowledgeMetadata
{
    public const string DocumentId = nameof(KnowledgeRecord.DocumentId);
    public const string ChunkId = nameof(KnowledgeRecord.ChunkId);
    public const string Title = nameof(KnowledgeRecord.Title);
    public const string Section = nameof(KnowledgeRecord.Section);
    public const string PlantId = nameof(KnowledgeRecord.PlantId);
    public const string DocumentStatus = nameof(KnowledgeRecord.DocumentStatus);
    public const string AllowedGroupIds = nameof(KnowledgeRecord.AllowedGroupIds);
    public const string Revision = nameof(KnowledgeRecord.Revision);
    public const string SourceUri = nameof(KnowledgeRecord.SourceUri);
    public const string ContentHash = nameof(KnowledgeRecord.ContentHash);

    /// <summary>
    /// Projects an enriched chunk onto the minimal indexed record.
    /// </summary>
    /// <remarks>
    /// <see cref="KnowledgeRecord.ContentVector"/> is deliberately left empty. Module 3 fills it in
    /// when the embedding generator is added, and the verification command asserts that it is still
    /// empty here so the boundary stays obvious.
    /// </remarks>
    public static KnowledgeRecord ToKnowledgeRecord(IngestionChunk<string> chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        return new KnowledgeRecord
        {
            DocumentId = Read<string>(chunk, DocumentId),
            ChunkId = Read<string>(chunk, ChunkId),
            Title = Read<string>(chunk, Title),
            Section = Read<string>(chunk, Section),
            Content = chunk.Content,
            PlantId = Read<string>(chunk, PlantId),
            DocumentStatus = Read<string>(chunk, DocumentStatus),
            AllowedGroupIds = Read<List<string>>(chunk, AllowedGroupIds),
            Revision = Read<int>(chunk, Revision),
            SourceUri = Read<string>(chunk, SourceUri),
            ContentHash = Read<string>(chunk, ContentHash)
        };
    }

    private static T Read<T>(IngestionChunk<string> chunk, string key) =>
        chunk.Metadata.TryGetValue(key, out object? value) && value is T typed
            ? typed
            : throw new InvalidOperationException(
                $"Chunk metadata is missing a usable '{key}' value. The chunk was not enriched.");
}