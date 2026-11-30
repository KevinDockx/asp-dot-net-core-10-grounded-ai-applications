using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Assistant.Configuration;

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
    /// The semantic configuration on the index, used to rerank the hybrid candidates.
    /// </summary>
    [Required]
    public string SemanticConfigurationName { get; set; } = string.Empty;
}