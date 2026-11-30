using System.Reflection;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Microsoft.Extensions.VectorData;
using Morrowfield.Knowledge;

namespace Morrowfield.Ingestion.Indexing;

/// <summary>
/// Creates the production knowledge index from the <see cref="KnowledgeRecord"/> contract, and adds
/// the semantic configuration the abstractions cannot express.
/// </summary>
/// <remarks>
/// <para>
/// The field layout comes from the attributes on <see cref="KnowledgeRecord"/>: the provider reads
/// them and creates the index. Semantic configuration is not part of the vector-store abstractions,
/// so it is added with the Azure AI Search SDK afterwards, using the <see cref="SearchIndexClient"/>
/// the collection already holds rather than a second connection and credential.
/// </para>
/// <para>
/// Creating and changing an index is a control-plane operation and needs <c>Search Service
/// Contributor</c>. Writing, removing, and reading records only needs <c>Search Index Data
/// Contributor</c>, which is a separate and narrower assignment.
/// </para>
/// </remarks>
internal static class KnowledgeIndexSchema
{
    /// <summary>
    /// Reads the index behavior of every field straight off the record contract, so the schema can be
    /// traced field by field before anything is created.
    /// </summary>
    public static IReadOnlyList<FieldDescription> Describe()
    {
        List<FieldDescription> fields = [];

        foreach (PropertyInfo property in typeof(KnowledgeRecord)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(p => p.MetadataToken))
        {
            string? behavior = DescribeBehavior(property);
            if (behavior is not null)
            {
                fields.Add(new FieldDescription(property.Name, FriendlyTypeName(property.PropertyType), behavior));
            }
        }

        return fields;
    }

    /// <summary>
    /// Creates the index if it is missing, then makes sure the semantic configuration is on it.
    /// </summary>
    public static async Task<SchemaOutcome> EnsureAsync(
        VectorStoreCollection<string, KnowledgeRecord> collection,
        string semanticConfigurationName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentException.ThrowIfNullOrWhiteSpace(semanticConfigurationName);

        bool existed = await collection.CollectionExistsAsync(cancellationToken);

        // The provider turns the attributes into fields, the vector profile, and the algorithm
        // configuration. It leaves an existing index alone.
        await collection.EnsureCollectionExistsAsync(cancellationToken);

        SearchIndexClient indexClient = GetSearchIndexClient(collection);
        SearchIndex index = await indexClient.GetIndexAsync(collection.Name, cancellationToken);

        bool semanticConfigurationExisted = index.SemanticSearch?.Configurations
            .Any(c => string.Equals(c.Name, semanticConfigurationName, StringComparison.Ordinal)) == true;

        if (!semanticConfigurationExisted)
        {
            index.SemanticSearch ??= new SemanticSearch();
            index.SemanticSearch.Configurations.Add(BuildSemanticConfiguration(semanticConfigurationName));
            index.SemanticSearch.DefaultConfigurationName = semanticConfigurationName;

            // onlyIfUnchanged uses the ETag of the index we just read, so a schema change made by
            // somebody else between the read and the write fails instead of being overwritten.
            await indexClient.CreateOrUpdateIndexAsync(index, allowIndexDowntime: false, onlyIfUnchanged: true, cancellationToken);
        }

        return new SchemaOutcome(collection.Name, existed, semanticConfigurationExisted, semanticConfigurationName);
    }

    /// <summary>
    /// Ranks on the document title, the section heading, and the chunk text, which are the three
    /// fields marked as full-text indexed. A semantic configuration can only name searchable fields.
    /// </summary>
    private static SemanticConfiguration BuildSemanticConfiguration(string name) =>
        new(name, new SemanticPrioritizedFields
        {
            TitleField = new SemanticField(nameof(KnowledgeRecord.Title)),
            KeywordsFields = { new SemanticField(nameof(KnowledgeRecord.Section)) },
            ContentFields = { new SemanticField(nameof(KnowledgeRecord.Content)) }
        });

    /// <summary>
    /// Asks the collection for the Azure AI Search client it is already using.
    /// </summary>
    /// <remarks>
    /// This is the supported way down to the service for the few things the abstractions do not
    /// cover. Building a second <see cref="SearchIndexClient"/> here would mean a second endpoint
    /// setting and a second credential path that could drift apart from the one the writes use.
    /// </remarks>
    private static SearchIndexClient GetSearchIndexClient(VectorStoreCollection<string, KnowledgeRecord> collection) =>
        collection.GetService(typeof(SearchIndexClient)) as SearchIndexClient
        ?? throw new InvalidOperationException(
            "The vector store collection did not provide a SearchIndexClient. Semantic configuration needs the Azure AI Search provider.");

    private static string? DescribeBehavior(PropertyInfo property)
    {
        if (property.GetCustomAttribute<VectorStoreKeyAttribute>() is not null)
        {
            return "key, filterable, retrievable";
        }

        if (property.GetCustomAttribute<VectorStoreVectorAttribute>() is { } vector)
        {
            return $"vector, {vector.Dimensions} dimensions, {vector.DistanceFunction}, {vector.IndexKind}";
        }

        if (property.GetCustomAttribute<VectorStoreDataAttribute>() is { } data)
        {
            List<string> behaviors = [];
            if (data.IsFullTextIndexed)
            {
                behaviors.Add("full-text searchable");
            }

            if (data.IsIndexed)
            {
                behaviors.Add("filterable");
            }

            behaviors.Add("retrievable");
            return string.Join(", ", behaviors);
        }

        return null;
    }

    private static string FriendlyTypeName(Type type) => type switch
    {
        _ when type == typeof(string) => "string",
        _ when type == typeof(int) => "int",
        _ when type == typeof(List<string>) => "List<string>",
        _ when type == typeof(ReadOnlyMemory<float>) => "ReadOnlyMemory<float>",
        _ => type.Name
    };

    internal sealed record FieldDescription(string Name, string Type, string Behavior);

    /// <param name="IndexName">The index the schema was applied to.</param>
    /// <param name="IndexExisted">Whether the index was already there, so no fields were created.</param>
    /// <param name="SemanticConfigurationExisted">Whether the semantic configuration was already there.</param>
    /// <param name="SemanticConfigurationName">The name of the semantic configuration.</param>
    internal sealed record SchemaOutcome(
        string IndexName,
        bool IndexExisted,
        bool SemanticConfigurationExisted,
        string SemanticConfigurationName);
}