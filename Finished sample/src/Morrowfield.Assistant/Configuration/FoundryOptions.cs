using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Assistant.Configuration;

/// <summary>
/// Non-secret settings for the Microsoft Foundry resource that hosts the model deployments.
/// </summary>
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
    /// The chat deployment name. Deployment names are passed to the SDK where a model name is expected.
    /// </summary>
    [Required]
    public string ChatDeploymentName { get; set; } = string.Empty;

    /// <summary>
    /// The embedding deployment name. Ingestion and query embeddings must use the same deployment.
    /// </summary>
    [Required]
    public string EmbeddingDeploymentName { get; set; } = string.Empty;

    /// <summary>
    /// The number of dimensions the embedding deployment returns, checked against the index field.
    /// </summary>
    [Range(1, 4096)]
    public int EmbeddingDimensions { get; set; }
}