using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Evaluation.Configuration;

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
    /// The prepared index built with the split-sections chunking profile, read only by evaluation.
    /// </summary>
    [Required]
    public string SplitSectionsIndexName { get; set; } = string.Empty;

    /// <summary>
    /// The semantic configuration on the index, used when a request asks for semantic ranking.
    /// </summary>
    [Required]
    public string SemanticConfigurationName { get; set; } = string.Empty;
}