using Azure;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.VectorData;
using Morrowfield.Ingestion.Configuration;
using Morrowfield.Ingestion.Indexing;
using Morrowfield.Knowledge;

namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// The production sink: embeds a document's chunks and upserts them into Azure AI Search, skipping
/// documents that have not changed and removing the chunks a revision leaves behind.
/// </summary>
/// <remarks>
/// <para>
/// The pipeline hands this writer one document at a time, which is exactly the unit the update path
/// works in. That is why the decisions live here: whether the document changed, what to embed, what
/// to upsert, and which of its previous chunks are now stale.
/// </para>
/// <para>
/// The order matters and is deliberate. Upsert first, remove stale chunks second, record the
/// checkpoint last. If a write fails, the old chunks are still there and the checkpoint still
/// describes the previous run, so the next run retries the document instead of leaving the index
/// half updated and believing it is current.
/// </para>
/// <para>
/// This writer does not dispose the collection it was given. The in-box vector store writer does
/// dispose its store, which makes the store unusable as soon as the pipeline goes out of scope. The
/// collection here is owned by the host.
/// </para>
/// </remarks>
internal sealed class AzureAISearchSinkWriter(
    VectorStoreCollection<string, KnowledgeRecord> collection,
    ChunkEmbedder embedder,
    IngestionCheckpoint checkpoint,
    AzureAISearchOptions options) : KnowledgeSink
{
    private readonly VectorStoreCollection<string, KnowledgeRecord> _collection = collection
        ?? throw new ArgumentNullException(nameof(collection));

    private readonly ChunkEmbedder _embedder = embedder ?? throw new ArgumentNullException(nameof(embedder));

    private readonly IngestionCheckpoint _checkpoint = checkpoint ?? throw new ArgumentNullException(nameof(checkpoint));

    private readonly int _batchSize = options?.UpsertBatchSize ?? throw new ArgumentNullException(nameof(options));

    private readonly List<DocumentIndexOutcome> _documents = [];

    private int _recordCount;

    public override int RecordCount => _recordCount;

    /// <summary>What happened to each document the pipeline handed over, in order.</summary>
    public IReadOnlyList<DocumentIndexOutcome> Documents => _documents;

    /// <summary>How many stale chunks were removed across the whole run.</summary>
    public int StaleRemovedCount => _documents.Sum(d => d.StaleRemovedCount);

    public ChunkEmbedder Embedder => _embedder;

    public IngestionCheckpoint Checkpoint => _checkpoint;

    public override async Task WriteAsync(
        IAsyncEnumerable<IngestionChunk<string>> chunks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        List<KnowledgeRecord> records = [];
        await foreach (IngestionChunk<string> chunk in chunks.WithCancellation(cancellationToken))
        {
            records.Add(KnowledgeMetadata.ToKnowledgeRecord(chunk));
        }

        if (records.Count == 0)
        {
            return;
        }

        // Every chunk of a document carries the same document identity and the same content hash.
        string documentId = records[0].DocumentId;
        string contentHash = records[0].ContentHash;

        // The skip decision happens before anything is embedded, because embedding is what costs.
        if (_checkpoint.IsUnchanged(documentId, contentHash))
        {
            _documents.Add(DocumentIndexOutcome.Skipped(documentId, records.Count));
            return;
        }

        int embeddingRequests = await _embedder.EmbedAsync(records, cancellationToken);

        int written = await UpsertAsync(documentId, records, cancellationToken);
        _recordCount += written;

        IReadOnlyList<string> stale = _checkpoint.StaleChunkIds(documentId, records.Select(r => r.ChunkId));
        if (stale.Count > 0)
        {
            await DeleteAsync(documentId, stale, cancellationToken);
        }

        _checkpoint.Record(documentId, contentHash, records.Select(r => r.ChunkId));
        _documents.Add(DocumentIndexOutcome.Written(documentId, records.Count, written, stale.Count, embeddingRequests));
    }

    /// <inheritdoc />
    public override Task CompleteAsync(CancellationToken cancellationToken = default) =>
        _checkpoint.SaveAsync(cancellationToken);

    /// <summary>
    /// Upserts the document's records in bounded batches, keyed by the stable <c>ChunkId</c>.
    /// </summary>
    /// <remarks>
    /// A failure names the batch and how many records of this document were already written, so a
    /// partial write can be diagnosed. It never includes chunk text or vectors. The exception is left
    /// to the pipeline, which reports this document as failed and carries on with the next one.
    /// </remarks>
    private async Task<int> UpsertAsync(string documentId, List<KnowledgeRecord> records, CancellationToken cancellationToken)
    {
        int written = 0;
        int batchCount = (records.Count + _batchSize - 1) / _batchSize;
        int batchNumber = 0;

        for (int start = 0; start < records.Count; start += _batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            batchNumber++;

            List<KnowledgeRecord> batch = [.. records.Skip(start).Take(_batchSize)];

            try
            {
                await _collection.UpsertAsync(batch, cancellationToken);
            }
            catch (Exception ex) when (ex is VectorStoreException or RequestFailedException)
            {
                throw new InvalidOperationException(
                    $"document '{documentId}': upsert batch {batchNumber} of {batchCount} failed after {written} of " +
                    $"{records.Count} records were written. Stale chunks were not removed and the checkpoint was not " +
                    $"updated, so rerunning retries this document. Reason: {ex.Message}",
                    ex);
            }

            written += batch.Count;
        }

        return written;
    }

    /// <summary>
    /// Removes the chunk keys this document used to have and no longer does.
    /// </summary>
    private async Task DeleteAsync(string documentId, IReadOnlyList<string> staleChunkIds, CancellationToken cancellationToken)
    {
        try
        {
            await _collection.DeleteAsync(staleChunkIds, cancellationToken);
        }
        catch (Exception ex) when (ex is VectorStoreException or RequestFailedException)
        {
            throw new InvalidOperationException(
                $"document '{documentId}': the current chunks were written, but {staleChunkIds.Count} stale chunks " +
                $"could not be removed, so superseded content is still searchable. Reason: {ex.Message}",
                ex);
        }
    }

    /// <param name="DocumentId">The controlled document identifier.</param>
    /// <param name="ChunkCount">How many chunks the document produced.</param>
    /// <param name="WrittenCount">How many records were upserted. Zero for a skipped document.</param>
    /// <param name="StaleRemovedCount">How many superseded chunks were removed.</param>
    /// <param name="EmbeddingRequests">How many embedding requests the document cost. Zero when skipped.</param>
    internal sealed record DocumentIndexOutcome(
        string DocumentId,
        bool WasSkipped,
        int ChunkCount,
        int WrittenCount,
        int StaleRemovedCount,
        int EmbeddingRequests)
    {
        public static DocumentIndexOutcome Skipped(string documentId, int chunkCount) =>
            new(documentId, true, chunkCount, 0, 0, 0);

        public static DocumentIndexOutcome Written(string documentId, int chunkCount, int writtenCount, int staleRemovedCount, int embeddingRequests) =>
            new(documentId, false, chunkCount, writtenCount, staleRemovedCount, embeddingRequests);
    }
}