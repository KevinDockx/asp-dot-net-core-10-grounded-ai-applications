using System.Diagnostics;
using Azure.Search.Documents.Indexes;
using CommunityToolkit.VectorData.AzureAISearch;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.VectorData;
using Morrowfield.Evaluation.Configuration;
using Morrowfield.Knowledge;
using Morrowfield.Retrieval;

namespace Morrowfield.Evaluation.Scoring;

/// <summary>
/// Opens the prepared indexes evaluation reads. Each index gets its own collection and its own
/// <see cref="KnowledgeRetriever"/>, with the embedding deployment and semantic configuration the
/// assistant uses.
/// </summary>
internal sealed class PreparedIndexes(
    SearchIndexClient searchIndexClient,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    AzureAISearchOptions options)
{
    private readonly Dictionary<ChunkingProfile, PreparedIndex> _opened = new();

    public PreparedIndex Open(ChunkingProfile chunking)
    {
        if (_opened.TryGetValue(chunking, out PreparedIndex? opened))
        {
            return opened;
        }

        string indexName = chunking switch
        {
            ChunkingProfile.Structural => options.IndexName,
            ChunkingProfile.SplitSections => options.SplitSectionsIndexName,
            _ => throw new UnreachableException($"Unknown chunking profile '{chunking}'.")
        };

        var collection = new AzureAISearchCollection<string, KnowledgeRecord>(searchIndexClient, indexName);

        // The report already lists every request's configuration and latency, so the retriever's own
        // log line per request would only repeat it between the results.
        var retriever = new KnowledgeRetriever(
            collection, embeddingGenerator, options.SemanticConfigurationName, NullLogger<KnowledgeRetriever>.Instance);

        var index = new PreparedIndex(chunking, indexName, collection, retriever);
        _opened.Add(chunking, index);
        return index;
    }
}

/// <param name="Chunking">Which prepared index this is.</param>
/// <param name="Name">The index name, from configuration.</param>
/// <param name="Collection">The indexed records, read directly to validate the labels.</param>
/// <param name="Retriever">The shared retrieval code, pointed at this index.</param>
internal sealed record PreparedIndex(
    ChunkingProfile Chunking,
    string Name,
    VectorStoreCollection<string, KnowledgeRecord> Collection,
    KnowledgeRetriever Retriever);
