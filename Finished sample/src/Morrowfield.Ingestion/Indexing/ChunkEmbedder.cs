using System.Diagnostics;
using Microsoft.Extensions.AI;
using Morrowfield.Ingestion.Configuration;
using Morrowfield.Knowledge;

namespace Morrowfield.Ingestion.Indexing;

/// <summary>
/// Fills in <see cref="KnowledgeRecord.ContentVector"/> for a document's chunks, in bounded batches,
/// through the <see cref="IEmbeddingGenerator{TInput, TEmbedding}"/> abstraction.
/// </summary>
/// <remarks>
/// <para>
/// Every embedding call costs money and time, so the counters here exist to make both visible. They
/// record how many requests were made, how many chunks went into them, and how long they took.
/// </para>
/// <para>
/// What they deliberately do not record is any chunk text or any vector. Diagnostics name chunks by
/// their key, because an ingestion log is one of the easiest places to leak restricted content.
/// </para>
/// </remarks>
internal sealed class ChunkEmbedder
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _generator;
    private readonly int _batchSize;
    private readonly int _expectedDimensions;

    public ChunkEmbedder(IEmbeddingGenerator<string, Embedding<float>> generator, FoundryOptions options)
    {
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        ArgumentNullException.ThrowIfNull(options);

        if (options.EmbeddingDimensions != KnowledgeRecord.ContentVectorDimensions)
        {
            throw new InvalidOperationException(
                $"Foundry:EmbeddingDimensions is {options.EmbeddingDimensions}, but the index vector field is " +
                $"{KnowledgeRecord.ContentVectorDimensions}. Indexed and query vectors have to use the same " +
                "deployment and the same dimensions, so change the setting or the record contract, and recreate the index.");
        }

        _batchSize = options.EmbeddingBatchSize;
        _expectedDimensions = options.EmbeddingDimensions;
    }

    /// <summary>The number of embedding requests made so far.</summary>
    public int RequestCount { get; private set; }

    /// <summary>The number of chunks sent in those requests.</summary>
    public int InputCount { get; private set; }

    /// <summary>The total time spent waiting for the embedding service.</summary>
    public TimeSpan Latency { get; private set; }

    /// <summary>The dimensions the service actually returned, or 0 before the first request.</summary>
    public int Dimensions { get; private set; }

    /// <summary>
    /// Embeds the content of every record and returns how many requests that took.
    /// </summary>
    public async Task<int> EmbedAsync(IReadOnlyList<KnowledgeRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);

        int requests = 0;

        for (int start = 0; start < records.Count; start += _batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            List<KnowledgeRecord> batch = [.. records.Skip(start).Take(_batchSize)];

            long startedAt = Stopwatch.GetTimestamp();
            GeneratedEmbeddings<Embedding<float>> embeddings = await _generator.GenerateAsync(
                batch.Select(record => record.Content),
                options: null,
                cancellationToken);
            Latency += Stopwatch.GetElapsedTime(startedAt);

            requests++;
            RequestCount++;
            InputCount += batch.Count;

            if (embeddings.Count != batch.Count)
            {
                throw new InvalidOperationException(
                    $"The embedding service returned {embeddings.Count} embeddings for {batch.Count} chunks.");
            }

            for (int i = 0; i < batch.Count; i++)
            {
                ReadOnlyMemory<float> vector = embeddings[i].Vector;

                if (vector.Length != _expectedDimensions)
                {
                    throw new InvalidOperationException(
                        $"Chunk '{batch[i].ChunkId}' was embedded with {vector.Length} dimensions but the index " +
                        $"field holds {_expectedDimensions}. Check that the deployment is the one this index was built for.");
                }

                Dimensions = vector.Length;
                batch[i].ContentVector = vector;
            }
        }

        return requests;
    }
}