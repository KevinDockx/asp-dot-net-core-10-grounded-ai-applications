using Microsoft.Extensions.DataIngestion;
using Microsoft.ML.Tokenizers;
using Morrowfield.Ingestion.Configuration;

namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// Composes and runs the one ingestion pipeline: discover, read and validate, chunk, enrich, write.
/// </summary>
/// <remarks>
/// The reader, the chunker, and the enricher are the same for every run. The sink is the only thing
/// that changes between inspecting the output locally and writing it to Azure AI Search.
/// </remarks>
internal static class IngestionRun
{
    /// <summary>
    /// Runs the pipeline into the inspection sink and reports where the output landed.
    /// </summary>
    public static async Task<IngestionRunReport> ExecuteAsync(
        IngestionOptions options,
        IReadOnlyList<FileInfo> sources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        var writer = new InspectionSinkWriter(options.OutputPath);
        IReadOnlyList<DocumentOutcome> documents = await ExecuteAsync(options, sources, writer, cancellationToken);

        return new IngestionRunReport(documents, writer.RecordCount, writer.OutputFilePath);
    }

    /// <summary>
    /// Runs the pipeline into the given sink.
    /// </summary>
    public static async Task<IReadOnlyList<DocumentOutcome>> ExecuteAsync(
        IngestionOptions options,
        IReadOnlyList<FileInfo> sources,
        KnowledgeSink sink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(sink);

        var reader = new FrontMatterMarkdownReader();

        // The size limit is measured with the tokenizer of the embedding model family, so a chunk that
        // fits here still fits when module 3 embeds it.
        var chunkerOptions = new IngestionChunkerOptions(TiktokenTokenizer.CreateForModel(options.TokenizerModel))
        {
            MaxTokensPerChunk = options.MaxTokensPerChunk
        };

        using var pipeline = new IngestionPipeline<string>(reader, new HeaderChunker(chunkerOptions), sink);
        pipeline.ChunkProcessors.Add(new KnowledgeChunkEnricher(reader));

        List<DocumentOutcome> outcomes = [];
        int written = 0;

        await foreach (IngestionResult result in pipeline.ProcessAsync(sources, cancellationToken))
        {
            // The preview pipeline reports a cancelled document as just another failed result and
            // carries on with the next file, so cancellation is turned back into a real stop here.
            cancellationToken.ThrowIfCancellationRequested();

            string sourceName = Path.GetFileName(result.DocumentId);

            if (result.Succeeded)
            {
                // The sink is the only place that knows how many records a document produced.
                int total = sink.RecordCount;
                outcomes.Add(new DocumentOutcome(sourceName, reader.GetMetadata(result.DocumentId).FrontMatter.DocumentId, total - written, null));
                written = total;
            }
            else
            {
                outcomes.Add(new DocumentOutcome(sourceName, null, 0, result.Exception!.Message));
            }
        }

        await sink.CompleteAsync(cancellationToken);

        return outcomes;
    }

    /// <param name="SourceName">The source file name. The full path is never reported.</param>
    /// <param name="DocumentId">The controlled document identifier, or <c>null</c> when the source was rejected.</param>
    /// <param name="RecordCount">How many records the document produced.</param>
    /// <param name="FailureReason">The single reason the source was rejected, or <c>null</c> when it succeeded.</param>
    internal sealed record DocumentOutcome(string SourceName, string? DocumentId, int RecordCount, string? FailureReason)
    {
        public bool Succeeded => FailureReason is null;
    }

    internal sealed record IngestionRunReport(
        IReadOnlyList<DocumentOutcome> Documents,
        int RecordCount,
        string OutputFilePath)
    {
        public int SucceededCount => Documents.Count(d => d.Succeeded);

        public int FailedCount => Documents.Count(d => !d.Succeeded);
    }
}