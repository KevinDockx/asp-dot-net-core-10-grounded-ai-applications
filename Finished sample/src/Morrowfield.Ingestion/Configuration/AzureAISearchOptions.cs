using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Ingestion.Configuration;

/// <summary>
/// Non-secret settings for the Azure AI Search service that stores the production knowledge index.
/// </summary>
public sealed class AzureAISearchOptions
{
    public const string SectionName = "AzureAISearch";

    [Required]
    [Url]
    public string Endpoint { get; set; } = string.Empty;

    [Required]
    public string IndexName { get; set; } = string.Empty;

    /// <summary>
    /// The semantic configuration added to the index. The vector-store abstractions do not emit one,
    /// so it is created with the Azure AI Search SDK and named here.
    /// </summary>
    [Required]
    public string SemanticConfigurationName { get; set; } = string.Empty;

    /// <summary>
    /// How many records are sent in one upload request. Batches are bounded so a large document
    /// cannot turn into one oversized request.
    /// </summary>
    [Range(1, 1000)]
    public int UpsertBatchSize { get; set; } = 25;
}