using System.Diagnostics;
using System.Linq.Expressions;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.VectorData;
using Morrowfield.Knowledge;

namespace Morrowfield.Retrieval;

/// <summary>
/// Retrieves applicable knowledge records for one request, in vector, keyword, or hybrid mode, with
/// optional semantic ranking.
/// </summary>
/// <remarks>
/// <para>
/// Vector and hybrid retrieval go through the vector-store abstractions. Keyword-only search and
/// semantic ranking are not part of those abstractions, so those two paths use the Azure AI Search
/// <see cref="SearchClient"/> the collection already holds, rather than a second connection and credential.
/// </para>
/// <para>
/// The applicability filter and, on the authenticated path, the group filter are joined into one
/// filter, so unauthorized records never become candidates.
/// </para>
/// <para>
/// The one log line per request names the mode, the filtered fields, and the timings. It never
/// contains the query text, filter values, retrieved content, or vectors.
/// </para>
/// </remarks>
public sealed class KnowledgeRetriever
{
    // Every record field except the vector, in the order the provider selects them, so the SDK paths
    // return the same fields as the vector-store paths.
    private static readonly string[] s_selectedFields =
    [
        nameof(KnowledgeRecord.ChunkId),
        nameof(KnowledgeRecord.DocumentId),
        nameof(KnowledgeRecord.Title),
        nameof(KnowledgeRecord.Section),
        nameof(KnowledgeRecord.Content),
        nameof(KnowledgeRecord.PlantId),
        nameof(KnowledgeRecord.DocumentStatus),
        nameof(KnowledgeRecord.AllowedGroupIds),
        nameof(KnowledgeRecord.Revision),
        nameof(KnowledgeRecord.SourceUri),
        nameof(KnowledgeRecord.ContentHash)
    ];

    private readonly VectorStoreCollection<string, KnowledgeRecord> _collection;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly string _semanticConfigurationName;
    private readonly ILogger<KnowledgeRetriever> _logger;

    /// <param name="collection">The indexed knowledge records.</param>
    /// <param name="embeddingGenerator">The same embedding deployment ingestion used, so query and content vectors are comparable.</param>
    /// <param name="semanticConfigurationName">The semantic configuration on the index, used when semantic ranking is requested.</param>
    /// <param name="logger">Receives one safe log line per request.</param>
    public KnowledgeRetriever(
        VectorStoreCollection<string, KnowledgeRecord> collection,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        string semanticConfigurationName,
        ILogger<KnowledgeRetriever> logger)
    {
        _collection = collection ?? throw new ArgumentNullException(nameof(collection));
        _embeddingGenerator = embeddingGenerator ?? throw new ArgumentNullException(nameof(embeddingGenerator));
        ArgumentException.ThrowIfNullOrWhiteSpace(semanticConfigurationName);
        _semanticConfigurationName = semanticConfigurationName;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<RetrievalResult> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        string requestId = Guid.NewGuid().ToString("N")[..8];
        long startedAt = Stopwatch.GetTimestamp();

        // Keyword search matches text, so only vector and hybrid requests pay for an embedding.
        ReadOnlyMemory<float> queryVector = default;
        TimeSpan? embeddingLatency = null;
        if (request.Mode != RetrievalMode.Keyword)
        {
            queryVector = await EmbedQueryAsync(request.QueryText, cancellationToken);
            embeddingLatency = Stopwatch.GetElapsedTime(startedAt);
        }

        long searchStartedAt = Stopwatch.GetTimestamp();
        IReadOnlyList<RetrievedRecord> records = request.Mode switch
        {
            RetrievalMode.Vector => await VectorSearchAsync(request, queryVector, cancellationToken),
            RetrievalMode.Keyword => await KeywordSearchAsync(request, cancellationToken),
            RetrievalMode.Hybrid when request.SemanticRanking => await SemanticHybridSearchAsync(request, queryVector, cancellationToken),
            RetrievalMode.Hybrid => await HybridSearchAsync(request, queryVector, cancellationToken),
            _ => throw new UnreachableException($"Validate() accepted an unknown retrieval mode '{request.Mode}'.")
        };
        TimeSpan searchLatency = Stopwatch.GetElapsedTime(searchStartedAt);

        IReadOnlyList<string> filterFields = GetFilterFields(request);

        _logger.LogInformation(
            "Retrieval {RequestId}: {Mode}, filter {FilterFields}, {ResultCount} results, embedding {EmbeddingLatency}, search {SearchMs} ms",
            requestId,
            request.SemanticRanking ? $"{request.Mode} + semantic" : request.Mode.ToString(),
            filterFields.Count == 0 ? "none" : string.Join("+", filterFields),
            records.Count,
            embeddingLatency is null ? "none" : $"{embeddingLatency.Value.TotalMilliseconds:F0} ms",
            $"{searchLatency.TotalMilliseconds:F0}");

        return new RetrievalResult
        {
            RequestId = requestId,
            Mode = request.Mode,
            SemanticRanking = request.SemanticRanking,
            Top = request.Top,
            FilterFields = filterFields,
            FilterExpression = ToODataFilter(request),
            Records = records,
            EmbeddingLatency = embeddingLatency,
            SearchLatency = searchLatency,
            TotalLatency = Stopwatch.GetElapsedTime(startedAt)
        };
    }

    private async Task<ReadOnlyMemory<float>> EmbedQueryAsync(string queryText, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<float> vector = await _embeddingGenerator.GenerateVectorAsync(queryText, options: null, cancellationToken);

        if (vector.Length != KnowledgeRecord.ContentVectorDimensions)
        {
            throw new InvalidOperationException(
                $"The query was embedded with {vector.Length} dimensions, but the index vector field holds " +
                $"{KnowledgeRecord.ContentVectorDimensions}. Use the embedding deployment and dimensions the index was built with.");
        }

        return vector;
    }

    private async Task<IReadOnlyList<RetrievedRecord>> VectorSearchAsync(
        RetrievalRequest request, ReadOnlyMemory<float> queryVector, CancellationToken cancellationToken)
    {
        var options = new VectorSearchOptions<KnowledgeRecord>
        {
            Filter = ToFilterExpression(request),
            VectorProperty = record => record.ContentVector
        };

        List<RetrievedRecord> records = [];
        await foreach (VectorSearchResult<KnowledgeRecord> result in _collection.SearchAsync(queryVector, request.Top, options, cancellationToken))
        {
            records.Add(FromKnowledgeRecord(records.Count + 1, result.Record, result.Score));
        }

        return records;
    }

    private async Task<IReadOnlyList<RetrievedRecord>> HybridSearchAsync(
        RetrievalRequest request, ReadOnlyMemory<float> queryVector, CancellationToken cancellationToken)
    {
        // Hybrid search is a separate capability interface, because not every vector store can run
        // a keyword query next to a vector query. The cast asks this provider whether it can.
        if (_collection is not IKeywordHybridSearchable<KnowledgeRecord> hybridSearch)
        {
            throw new InvalidOperationException(
                $"The vector store collection '{_collection.GetType().Name}' does not support hybrid search. Use vector mode, or a provider that implements {nameof(IKeywordHybridSearchable<KnowledgeRecord>)}.");
        }

        var options = new HybridSearchOptions<KnowledgeRecord>
        {
            Filter = ToFilterExpression(request),
            VectorProperty = record => record.ContentVector,
            AdditionalProperty = record => record.Content
        };

        List<RetrievedRecord> records = [];
        await foreach (VectorSearchResult<KnowledgeRecord> result in hybridSearch.HybridSearchAsync(
            queryVector, [request.QueryText], request.Top, options, cancellationToken))
        {
            records.Add(FromKnowledgeRecord(records.Count + 1, result.Record, result.Score));
        }

        return records;
    }

    private async Task<IReadOnlyList<RetrievedRecord>> KeywordSearchAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        // The abstractions only offer vector and hybrid search, so a keyword-only query goes through the SDK.
        SearchOptions options = CreateSearchOptions(request);

        return await SearchAsync(request.QueryText, options, cancellationToken);
    }

    private async Task<IReadOnlyList<RetrievedRecord>> SemanticHybridSearchAsync(
        RetrievalRequest request, ReadOnlyMemory<float> queryVector, CancellationToken cancellationToken)
    {
        // Semantic ranking is not exposed through the abstractions, so this request is built with the SDK.
        // It mirrors the request the provider sends for hybrid search: the query text searched in Content
        // only, one vector query on ContentVector with k = top, top as the result size, the same
        // applicability filter, and every field except the vector selected. Turning semantic ranking on
        // therefore changes the reranking, not the candidates asked for.
        SearchOptions options = CreateSearchOptions(request);

        options.VectorSearch = new VectorSearchOptions
        {
            Queries =
            {
                new VectorizedQuery(queryVector)
                {
                    KNearestNeighborsCount = request.Top,
                    Fields = { nameof(KnowledgeRecord.ContentVector) }
                }
            }
        };
        options.QueryType = SearchQueryType.Semantic;
        options.SemanticSearch = new SemanticSearchOptions
        {
            SemanticConfigurationName = _semanticConfigurationName
        };

        return await SearchAsync(request.QueryText, options, cancellationToken);
    }

    /// <summary>
    /// The parts both SDK paths share: full-text search in Content only, which is the same field the
    /// hybrid keyword half searches, plus the applicability filter, the result count, and the fields.
    /// </summary>
    private static SearchOptions CreateSearchOptions(RetrievalRequest request)
    {
        var options = new SearchOptions
        {
            Filter = ToODataFilter(request),
            Size = request.Top
        };

        options.SearchFields.Add(nameof(KnowledgeRecord.Content));

        foreach (string field in s_selectedFields)
        {
            options.Select.Add(field);
        }

        return options;
    }

    private async Task<IReadOnlyList<RetrievedRecord>> SearchAsync(string searchText, SearchOptions options, CancellationToken cancellationToken)
    {
        Response<SearchResults<SearchDocument>> response =
            await GetSearchClient().SearchAsync<SearchDocument>(searchText, options, cancellationToken);

        List<RetrievedRecord> records = [];
        await foreach (SearchResult<SearchDocument> result in response.Value.GetResultsAsync().WithCancellation(cancellationToken))
        {
            records.Add(FromSearchDocument(records.Count + 1, result));
        }

        return records;
    }

    /// <summary>
    /// The filtered field names, which are safe to log because they name fields, not values.
    /// </summary>
    private static IReadOnlyList<string> GetFilterFields(RetrievalRequest request)
    {
        List<string> fields = [.. request.Applicability?.FieldNames ?? []];
        if (request.Groups is not null)
        {
            fields.Add(nameof(KnowledgeRecord.AllowedGroupIds));
        }

        return fields;
    }

    /// <summary>
    /// The applicability and group filters joined with AND, for the vector-store paths.
    /// </summary>
    private static Expression<Func<KnowledgeRecord, bool>>? ToFilterExpression(RetrievalRequest request)
    {
        Expression<Func<KnowledgeRecord, bool>>? applicability = request.Applicability?.ToExpression();
        Expression<Func<KnowledgeRecord, bool>>? groups = request.Groups?.ToExpression();

        return applicability is not null && groups is not null
            ? FilterExpressions.And(applicability, groups)
            : applicability ?? groups;
    }

    /// <summary>
    /// The same joined filter as OData, for the SDK paths, or <see langword="null"/> without a filter.
    /// </summary>
    private static string? ToODataFilter(RetrievalRequest request)
    {
        List<string> clauses = [];
        if (request.Applicability is not null)
        {
            clauses.Add(request.Applicability.ToODataFilter());
        }

        if (request.Groups is not null)
        {
            clauses.Add(request.Groups.ToODataFilter());
        }

        return clauses.Count == 0 ? null : string.Join(" and ", clauses);
    }

    /// <summary>
    /// Asks the collection for the Azure AI Search client it is already using.
    /// </summary>
    private SearchClient GetSearchClient() =>
        _collection.GetService(typeof(SearchClient)) as SearchClient
        ?? throw new InvalidOperationException(
            "The vector store collection did not provide a SearchClient. Keyword-only search and semantic ranking need the Azure AI Search provider.");

    private static RetrievedRecord FromKnowledgeRecord(int rank, KnowledgeRecord record, double? score) =>
        new(rank,
            record.ChunkId,
            record.DocumentId,
            record.Title,
            record.Section,
            record.Content,
            record.PlantId,
            record.DocumentStatus,
            record.AllowedGroupIds,
            record.Revision,
            record.SourceUri,
            score,
            RerankerScore: null);

    private static RetrievedRecord FromSearchDocument(int rank, SearchResult<SearchDocument> result)
    {
        SearchDocument document = result.Document;

        return new(rank,
            document.GetString(nameof(KnowledgeRecord.ChunkId)),
            document.GetString(nameof(KnowledgeRecord.DocumentId)),
            document.GetString(nameof(KnowledgeRecord.Title)),
            document.GetString(nameof(KnowledgeRecord.Section)),
            document.GetString(nameof(KnowledgeRecord.Content)),
            document.GetString(nameof(KnowledgeRecord.PlantId)),
            document.GetString(nameof(KnowledgeRecord.DocumentStatus)),
            [.. document.GetStringCollection(nameof(KnowledgeRecord.AllowedGroupIds)) ?? []],
            document.GetInt32(nameof(KnowledgeRecord.Revision)) ?? 0,
            document.GetString(nameof(KnowledgeRecord.SourceUri)),
            result.Score,
            result.SemanticSearch?.RerankerScore);
    }
}