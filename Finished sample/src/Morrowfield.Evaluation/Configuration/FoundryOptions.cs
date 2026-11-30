using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Evaluation.Configuration;

/// <summary>
/// Non-secret settings for the Microsoft Foundry resource that hosts the embedding deployment.
/// </summary>
/// <remarks>
/// Retrieval embeds the query, so this runner binds the embedding half of the Foundry settings. They
/// have to name the same deployment and dimensions ingestion used, or query and content vectors are
/// not comparable.
/// </remarks>
public sealed class FoundryOptions
{
    public const string SectionName = "Foundry";

    /// <summary>
    /// The Foundry resource's Azure OpenAI v1 endpoint, ending in /openai/v1/.
    /// </summary>
    [Required]
    [Url]
    public string InferenceEndpoint { get; set; } = string.Empty;

    /// <summary>
    /// The embedding deployment name. Deployment names are passed to the SDK where a model name is
    /// expected, and a deployment name is not the catalog model identifier.
    /// </summary>
    [Required]
    public string EmbeddingDeploymentName { get; set; } = string.Empty;

    /// <summary>
    /// The number of dimensions the deployment returns, checked against the index field.
    /// </summary>
    [Range(1, 4096)]
    public int EmbeddingDimensions { get; set; }
}