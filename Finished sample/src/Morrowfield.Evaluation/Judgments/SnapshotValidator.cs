using Microsoft.Extensions.VectorData;
using Morrowfield.Evaluation.Scoring;
using Morrowfield.Knowledge;

namespace Morrowfield.Evaluation.Judgments;

/// <summary>
/// Checks the judgments against one prepared index: every snapshot document is there at its expected
/// revision, and every label resolves to at least one indexed record.
/// </summary>
/// <remarks>
/// A label that resolves to nothing would silently count as "not found" and drag recall down for the
/// wrong reason, so evaluation refuses to run until every label resolves.
/// </remarks>
internal static class SnapshotValidator
{
    // Far more than any document in the corpus produces, even when its sections are split.
    private const int MaxRecordsPerDocument = 100;

    public static async Task<IndexValidation> ValidateAsync(JudgmentSet judgments, PreparedIndex index, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(judgments);
        ArgumentNullException.ThrowIfNull(index);

        List<KnowledgeRecord> records = [];
        List<SnapshotCheck> snapshot = [];

        foreach (SnapshotDocument expected in judgments.Snapshot.Documents)
        {
            List<KnowledgeRecord> documentRecords = await ReadDocumentAsync(index.Collection, expected.DocumentId, cancellationToken);

            snapshot.Add(new SnapshotCheck(expected, documentRecords.Count, [.. documentRecords.Select(record => record.Revision).Distinct().Order()]));
            records.AddRange(documentRecords);
        }

        List<LabelResolution> labels = [];

        foreach (SectionLabel label in judgments.Labels)
        {
            // A label resolves to every record that carries its document and, when it names one, its section.
            List<string> chunkIds = [.. records.Where(record => label.Matches(record.DocumentId, record.Section)).Select(record => record.ChunkId)];
            labels.Add(new LabelResolution(label, chunkIds));
        }

        return new IndexValidation(index.Name, judgments.Labels.Count, snapshot, labels);
    }

    /// <summary>
    /// Reads one document's records with a typed filter on the indexed DocumentId field. Section is not
    /// filterable, so sections are matched here, on the records that come back.
    /// </summary>
    private static async Task<List<KnowledgeRecord>> ReadDocumentAsync(
        VectorStoreCollection<string, KnowledgeRecord> collection, string documentId, CancellationToken cancellationToken)
    {
        List<KnowledgeRecord> records = [];
        await foreach (KnowledgeRecord record in collection.GetAsync(
            candidate => candidate.DocumentId == documentId, MaxRecordsPerDocument, cancellationToken: cancellationToken))
        {
            records.Add(record);
        }

        return records;
    }
}

/// <param name="IndexName">The index that was checked.</param>
/// <param name="ExpectedLabelCount">How many distinct labels the judgments hold.</param>
/// <param name="Snapshot">One check per snapshot document.</param>
/// <param name="Labels">One resolution per label that was checked.</param>
internal sealed record IndexValidation(
    string IndexName,
    int ExpectedLabelCount,
    IReadOnlyList<SnapshotCheck> Snapshot,
    IReadOnlyList<LabelResolution> Labels)
{
    /// <summary>A label that was never checked counts as a failure, not as a pass.</summary>
    public int FailureCount =>
        Snapshot.Count(check => !check.Passed)
        + Labels.Count(label => !label.Resolved)
        + (ExpectedLabelCount - Labels.Count);

    public bool Passed => FailureCount == 0;
}

/// <param name="Expected">The document and the revision the labels were written against.</param>
/// <param name="RecordCount">How many records the index holds for the document.</param>
/// <param name="Revisions">The distinct revisions those records carry.</param>
internal sealed record SnapshotCheck(SnapshotDocument Expected, int RecordCount, IReadOnlyList<int> Revisions)
{
    public bool Passed => RecordCount > 0 && Revisions.All(revision => revision == Expected.Revision);
}

/// <param name="Label">The labeled section or document.</param>
/// <param name="ChunkIds">The keys of the records it resolves to. One per section in the production index.</param>
internal sealed record LabelResolution(SectionLabel Label, IReadOnlyList<string> ChunkIds)
{
    public bool Resolved => ChunkIds.Count > 0;
}
