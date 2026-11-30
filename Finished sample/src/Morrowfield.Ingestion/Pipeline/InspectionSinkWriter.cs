using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DataIngestion;
using Morrowfield.Knowledge;

namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// Writes accepted chunks to a readable JSON file so the pipeline output can be inspected before
/// anything is embedded or indexed.
/// </summary>
/// <remarks>
/// <para>
/// This is one of the two sinks behind <see cref="KnowledgeSink"/>, and it is diagnostic only.
/// Module 3 adds <see cref="AzureAISearchSinkWriter"/>, which pushes the same
/// <see cref="KnowledgeRecord"/> values to Azure AI Search. Nothing else in the pipeline changes,
/// which is the point of putting the sink behind <see cref="IngestionChunkWriter{T}"/>.
/// </para>
/// <para>
/// The pipeline calls <see cref="WriteAsync"/> once per document, so records are collected here and
/// the file is written once, by <see cref="SaveAsync"/>, after the whole run has finished.
/// </para>
/// </remarks>
internal sealed class InspectionSinkWriter(string outputDirectory) : KnowledgeSink
{
    public const string FileName = "knowledge-records.json";
    public const string PreviousFileName = "knowledge-records.previous.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        // Keeps https:// and the Markdown headings readable on screen instead of escaped.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly string _outputDirectory = !string.IsNullOrWhiteSpace(outputDirectory)
        ? Path.GetFullPath(outputDirectory)
        : throw new ArgumentException("An output directory is required.", nameof(outputDirectory));

    private readonly List<KnowledgeRecord> _records = [];

    public string OutputFilePath => Path.Combine(_outputDirectory, FileName);

    public override int RecordCount => _records.Count;

    public IReadOnlyList<KnowledgeRecord> Records => _records;

    public override async Task WriteAsync(
        IAsyncEnumerable<IngestionChunk<string>> chunks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        await foreach (IngestionChunk<string> chunk in chunks.WithCancellation(cancellationToken))
        {
            _records.Add(KnowledgeMetadata.ToKnowledgeRecord(chunk));
        }
    }

    /// <inheritdoc />
    public override Task CompleteAsync(CancellationToken cancellationToken = default) =>
        SaveAsync(cancellationToken);

    /// <summary>
    /// Writes the collected records, keeping the previous run's file so the two can be compared.
    /// </summary>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_outputDirectory);

        string current = OutputFilePath;
        if (File.Exists(current))
        {
            File.Copy(current, Path.Combine(_outputDirectory, PreviousFileName), overwrite: true);
        }

        await using FileStream stream = File.Create(current);
        await JsonSerializer.SerializeAsync(stream, _records, SerializerOptions, cancellationToken);
    }
}