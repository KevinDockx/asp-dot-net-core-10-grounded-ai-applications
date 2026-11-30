using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Ingestion.Configuration;

/// <summary>
/// Non-secret settings for the Microsoft Foundry resource that hosts the embedding deployment.
/// </summary>
/// <remarks>
/// Ingestion only embeds, so it binds the embedding half of the Foundry settings. The assistant binds
/// its own, including the chat deployment.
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
    /// The number of dimensions the deployment returns. Indexed and query vectors have to use the
    /// same deployment and the same dimensions, so this is checked against the index field.
    /// </summary>
    [Range(1, 4096)]
    public int EmbeddingDimensions { get; set; }

    /// <summary>
    /// How many chunks are sent in one embedding request.
    /// </summary>
    [Range(1, 256)]
    public int EmbeddingBatchSize { get; set; } = 16;
}