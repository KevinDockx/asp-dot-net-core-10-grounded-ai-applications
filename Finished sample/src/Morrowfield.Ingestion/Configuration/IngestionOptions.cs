using System.ComponentModel.DataAnnotations;

namespace Morrowfield.Ingestion.Configuration;

/// <summary>
/// Non-secret settings for the offline ingestion run. Paths are relative to the solution folder.
/// </summary>
public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";

    /// <summary>
    /// The folder holding the controlled Markdown corpus.
    /// </summary>
    [Required]
    public string CorpusPath { get; set; } = string.Empty;

    /// <summary>
    /// The folder the inspection sink writes to. It is a diagnostic boundary, not a store.
    /// </summary>
    [Required]
    public string OutputPath { get; set; } = string.Empty;

    /// <summary>
    /// The folder holding the ingestion checkpoint, which records what was last indexed per document.
    /// </summary>
    [Required]
    public string StatePath { get; set; } = string.Empty;

    /// <summary>
    /// The chunk size limit, in tokens. It has to be large enough to keep a complete procedure
    /// section, with its conditions, inside one chunk.
    /// </summary>
    [Range(100, 8000)]
    public int MaxTokensPerChunk { get; set; } = 1000;

    /// <summary>
    /// The tokenizer model used to measure chunk size. It matches the embedding model family,
    /// so the size limit means the same thing here as it will at embedding time.
    /// </summary>
    [Required]
    public string TokenizerModel { get; set; } = string.Empty;

    /// <summary>
    /// What a healthy run of the controlled corpus produces. The verification command checks against these.
    /// </summary>
    [Range(1, 100)]
    public int ExpectedDocumentCount { get; set; }

    /// <inheritdoc cref="ExpectedDocumentCount"/>
    [Range(1, 1000)]
    public int ExpectedRecordCount { get; set; }
}