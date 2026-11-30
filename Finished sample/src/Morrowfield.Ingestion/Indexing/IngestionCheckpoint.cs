using System.Text.Json;
using System.Text.Json.Serialization;

namespace Morrowfield.Ingestion.Indexing;

/// <summary>
/// Remembers what was last indexed for each document, so an unchanged source can be skipped and a
/// changed one can have its stale chunks removed.
/// </summary>
/// <remarks>
/// <para>
/// This is deliberately the smallest thing that answers two questions: has this document changed
/// since the last run, and which chunk keys did it have then. It is not a synchronization engine,
/// and it is not the source of truth. If it is deleted, the next run re-embeds and re-upserts
/// everything, which is safe because the chunk keys are derived from content.
/// </para>
/// <para>
/// The index name is stored with it. A checkpoint that was written against a different index says
/// nothing about this one, so it is ignored rather than trusted.
/// </para>
/// </remarks>
internal sealed class IngestionCheckpoint
{
    public const string FileName = "ingestion-checkpoint.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly Dictionary<string, DocumentEntry> _documents;

    private IngestionCheckpoint(string filePath, string indexName, Dictionary<string, DocumentEntry> documents)
    {
        FilePath = filePath;
        IndexName = indexName;
        _documents = documents;
    }

    public string FilePath { get; }

    public string IndexName { get; }

    /// <summary>
    /// Whether the checkpoint was carried over from a previous run, rather than started empty.
    /// </summary>
    public bool WasLoaded { get; private init; }

    public static IngestionCheckpoint Load(string stateDirectory, string indexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(indexName);

        string filePath = Path.Combine(Path.GetFullPath(stateDirectory), FileName);
        if (!File.Exists(filePath))
        {
            return new IngestionCheckpoint(filePath, indexName, []);
        }

        CheckpointFile? file = JsonSerializer.Deserialize<CheckpointFile>(File.ReadAllText(filePath));

        if (file is null || !string.Equals(file.IndexName, indexName, StringComparison.OrdinalIgnoreCase))
        {
            return new IngestionCheckpoint(filePath, indexName, []);
        }

        return new IngestionCheckpoint(filePath, indexName, new Dictionary<string, DocumentEntry>(file.Documents, StringComparer.Ordinal))
        {
            WasLoaded = true
        };
    }

    /// <summary>
    /// Whether this document was indexed before with exactly this content.
    /// </summary>
    public bool IsUnchanged(string documentId, string contentHash) =>
        _documents.TryGetValue(documentId, out DocumentEntry? entry)
        && string.Equals(entry.ContentHash, contentHash, StringComparison.Ordinal);

    /// <summary>
    /// The chunk keys this document had last time that its current chunks no longer use.
    /// </summary>
    public IReadOnlyList<string> StaleChunkIds(string documentId, IEnumerable<string> currentChunkIds)
    {
        ArgumentNullException.ThrowIfNull(currentChunkIds);

        if (!_documents.TryGetValue(documentId, out DocumentEntry? entry))
        {
            return [];
        }

        HashSet<string> current = [.. currentChunkIds];
        return [.. entry.ChunkIds.Where(id => !current.Contains(id))];
    }

    /// <summary>
    /// Records a document as indexed. This happens only after its writes have succeeded, so a failed
    /// document is retried on the next run instead of being skipped.
    /// </summary>
    public void Record(string documentId, string contentHash, IEnumerable<string> chunkIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        ArgumentNullException.ThrowIfNull(chunkIds);

        _documents[documentId] = new DocumentEntry
        {
            ContentHash = contentHash,
            ChunkIds = [.. chunkIds],
            IndexedUtc = DateTimeOffset.UtcNow
        };
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

        var file = new CheckpointFile
        {
            IndexName = IndexName,
            Documents = _documents
        };

        await using FileStream stream = File.Create(FilePath);
        await JsonSerializer.SerializeAsync(stream, file, SerializerOptions, cancellationToken);
    }

    internal sealed class CheckpointFile
    {
        public string IndexName { get; set; } = string.Empty;

        public Dictionary<string, DocumentEntry> Documents { get; set; } = [];
    }

    internal sealed class DocumentEntry
    {
        public string ContentHash { get; set; } = string.Empty;

        public List<string> ChunkIds { get; set; } = [];

        public DateTimeOffset IndexedUtc { get; set; }
    }
}