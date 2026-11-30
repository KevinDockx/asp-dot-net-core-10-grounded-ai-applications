using Microsoft.Extensions.DataIngestion;

namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// The sink boundary of the ingestion pipeline.
/// </summary>
/// <remarks>
/// The pipeline only needs <see cref="IngestionChunkWriter{T}"/>. This adds the two things the run
/// itself needs from a sink, whichever one is plugged in: how many records it accepted, and a single
/// point where it finishes its work after the last document. Swapping the inspection sink for the
/// Azure AI Search sink is then a one-line change, because nothing else in the pipeline knows which
/// of the two it is talking to.
/// </remarks>
internal abstract class KnowledgeSink : IngestionChunkWriter<string>
{
    /// <summary>
    /// How many records the sink has taken so far. The run reads it after each document to report
    /// per-document counts.
    /// </summary>
    public abstract int RecordCount { get; }

    /// <summary>
    /// Called once, after the last document has been through the pipeline.
    /// </summary>
    public abstract Task CompleteAsync(CancellationToken cancellationToken = default);
}