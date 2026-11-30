using Microsoft.Extensions.VectorData;

namespace Morrowfield.Knowledge;

/// <summary>
/// One indexed chunk of a Morrowfield source document. Ingestion writes this shape and retrieval
/// reads it, so every property has to earn its place.
/// </summary>
/// <remarks>
/// <para>
/// The attributes are the index schema. <c>Microsoft.Extensions.VectorData</c> reads them to create
/// the Azure AI Search index, so the field behavior lives next to the field it describes instead of
/// in a separate schema file that can drift away from this contract.
/// </para>
/// <para>
/// Only the abstractions package is referenced here. The provider, the Azure SDK, and the credential
/// stay in the applications that actually talk to the service.
/// </para>
/// </remarks>
public class KnowledgeRecord
{
    /// <summary>
    /// The length of <see cref="ContentVector"/>. It has to match the embedding deployment, and an
    /// attribute needs a constant, so the two are checked against each other at run time.
    /// </summary>
    public const int ContentVectorDimensions = 1536;

    /// <summary>
    /// Identifies the source document, so all chunks of one document can be updated or removed together.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public required string DocumentId { get; set; }

    /// <summary>
    /// Identifies this chunk. It stays stable for unchanged content and is the key of the indexed record.
    /// </summary>
    [VectorStoreKey]
    public required string ChunkId { get; set; }

    [VectorStoreData(IsFullTextIndexed = true)]
    public required string Title { get; set; }

    /// <summary>
    /// Where the chunk sits inside the document, such as the procedure section it was taken from.
    /// </summary>
    [VectorStoreData(IsFullTextIndexed = true)]
    public required string Section { get; set; }

    [VectorStoreData(IsFullTextIndexed = true)]
    public required string Content { get; set; }

    /// <summary>
    /// The embedding of <see cref="Content"/>, used for vector retrieval.
    /// </summary>
    [VectorStoreVector(ContentVectorDimensions, DistanceFunction = DistanceFunction.CosineSimilarity, IndexKind = IndexKind.Hnsw)]
    public ReadOnlyMemory<float> ContentVector { get; set; }

    /// <summary>
    /// The plant the content applies to, filtered against the caller's trusted plant claim.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public required string PlantId { get; set; }

    /// <summary>
    /// Whether this is the current controlled version of the source, so superseded content can be filtered out.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public required string DocumentStatus { get; set; }

    /// <summary>
    /// The groups allowed to see this content, filtered against the caller's trusted group claims.
    /// </summary>
    /// <remarks>
    /// This is a <see cref="List{T}"/> rather than an <see cref="IList{T}"/> because the Azure AI Search
    /// provider maps arrays and <see cref="List{T}"/> onto a filterable collection field and rejects
    /// other list types.
    /// </remarks>
    [VectorStoreData(IsIndexed = true)]
    public required List<string> AllowedGroupIds { get; set; }

    /// <summary>
    /// The source revision, so an answer can be traced back to the version it was built from.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public required int Revision { get; set; }

    /// <summary>
    /// Where the source document lives. Citations are resolved from this trusted value, never from model output.
    /// </summary>
    [VectorStoreData]
    public required string SourceUri { get; set; }

    /// <summary>
    /// Hash of the source content, used to skip unchanged documents on a repeat ingestion run.
    /// </summary>
    [VectorStoreData]
    public required string ContentHash { get; set; }
}