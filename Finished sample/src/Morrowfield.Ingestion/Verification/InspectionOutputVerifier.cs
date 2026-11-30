using System.Text.Json;
using Morrowfield.Ingestion.Configuration;
using Morrowfield.Ingestion.Pipeline;
using Morrowfield.Knowledge;

namespace Morrowfield.Ingestion.Verification;

/// <summary>
/// Checks the inspection output against the minimal record contract, and checks the current run
/// against the previous one.
/// </summary>
/// <remarks>
/// This establishes the verified baseline the embedding and indexing work builds on. It reads the
/// same JSON file the previous clip inspected by eye, so nothing is verified that was not also shown.
/// </remarks>
internal static class InspectionOutputVerifier
{
    public static IReadOnlyList<CheckResult> Verify(IngestionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        string currentPath = Path.Combine(options.OutputPath, InspectionSinkWriter.FileName);
        string previousPath = Path.Combine(options.OutputPath, InspectionSinkWriter.PreviousFileName);

        if (!File.Exists(currentPath))
        {
            return [CheckResult.Fail("Inspection output exists", $"'{currentPath}' was not found. Run ingestion first.")];
        }

        List<KnowledgeRecord> current = Read(currentPath);
        List<KnowledgeRecord>? previous = File.Exists(previousPath) ? Read(previousPath) : null;

        return
        [
            CheckDocumentCount(current, options.ExpectedDocumentCount),
            CheckRecordCount(current, options.ExpectedRecordCount),
            CheckRequiredFields(current),
            CheckChunkIdsUnique(current),
            CheckChunkIdsTraceable(current),
            CheckVectorsEmpty(current),
            CheckIdStability(current, previous),
            CheckHashStability(current, previous)
        ];
    }

    private static CheckResult CheckDocumentCount(List<KnowledgeRecord> records, int expected)
    {
        int actual = records.Select(r => r.DocumentId).Distinct(StringComparer.Ordinal).Count();

        return actual == expected
            ? CheckResult.Pass("Document count", $"{actual} documents")
            : CheckResult.Fail("Document count", $"expected {expected} documents but found {actual}");
    }

    private static CheckResult CheckRecordCount(List<KnowledgeRecord> records, int expected) =>
        records.Count == expected
            ? CheckResult.Pass("Record count", $"{records.Count} records")
            : CheckResult.Fail("Record count", $"expected {expected} records but found {records.Count}");

    private static CheckResult CheckRequiredFields(List<KnowledgeRecord> records)
    {
        foreach (KnowledgeRecord record in records)
        {
            string? missing = MissingField(record);
            if (missing is not null)
            {
                return CheckResult.Fail("Required fields", $"record '{record.ChunkId}' has no usable '{missing}'");
            }
        }

        return CheckResult.Pass("Required fields", $"all {records.Count} records carry the minimal record fields");
    }

    private static string? MissingField(KnowledgeRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.DocumentId)) return nameof(record.DocumentId);
        if (string.IsNullOrWhiteSpace(record.ChunkId)) return nameof(record.ChunkId);
        if (string.IsNullOrWhiteSpace(record.Title)) return nameof(record.Title);
        if (string.IsNullOrWhiteSpace(record.Section)) return nameof(record.Section);
        if (string.IsNullOrWhiteSpace(record.Content)) return nameof(record.Content);
        if (string.IsNullOrWhiteSpace(record.PlantId)) return nameof(record.PlantId);
        if (string.IsNullOrWhiteSpace(record.DocumentStatus)) return nameof(record.DocumentStatus);
        if (record.AllowedGroupIds.Count == 0) return nameof(record.AllowedGroupIds);
        if (record.Revision < 1) return nameof(record.Revision);
        if (string.IsNullOrWhiteSpace(record.SourceUri)) return nameof(record.SourceUri);
        if (string.IsNullOrWhiteSpace(record.ContentHash)) return nameof(record.ContentHash);

        return null;
    }

    private static CheckResult CheckChunkIdsUnique(List<KnowledgeRecord> records)
    {
        int distinct = records.Select(r => r.ChunkId).Distinct(StringComparer.Ordinal).Count();

        return distinct == records.Count
            ? CheckResult.Pass("Chunk key uniqueness", $"{distinct} distinct keys")
            : CheckResult.Fail("Chunk key uniqueness", $"{records.Count - distinct} duplicate keys");
    }

    private static CheckResult CheckChunkIdsTraceable(List<KnowledgeRecord> records)
    {
        KnowledgeRecord? orphan = records.Find(r => !r.ChunkId.StartsWith(r.DocumentId + "-", StringComparison.Ordinal));

        return orphan is null
            ? CheckResult.Pass("Source traceability", "every chunk key names its source document")
            : CheckResult.Fail("Source traceability", $"'{orphan.ChunkId}' does not name document '{orphan.DocumentId}'");
    }

    private static CheckResult CheckVectorsEmpty(List<KnowledgeRecord> records)
    {
        int embedded = records.Count(r => !r.ContentVector.IsEmpty);

        return embedded == 0
            ? CheckResult.Pass("Embedding boundary", "no record carries a vector yet")
            : CheckResult.Fail("Embedding boundary", $"{embedded} records already carry a vector");
    }

    private static CheckResult CheckIdStability(List<KnowledgeRecord> current, List<KnowledgeRecord>? previous)
    {
        if (previous is null)
        {
            return CheckResult.Fail("Chunk key stability", "there is no previous run to compare with. Run ingestion twice.");
        }

        HashSet<string> currentIds = [.. current.Select(r => r.ChunkId)];
        HashSet<string> previousIds = [.. previous.Select(r => r.ChunkId)];

        return currentIds.SetEquals(previousIds)
            ? CheckResult.Pass("Chunk key stability", $"all {currentIds.Count} keys match the previous run")
            : CheckResult.Fail("Chunk key stability", $"{currentIds.Except(previousIds).Count()} added, {previousIds.Except(currentIds).Count()} removed");
    }

    private static CheckResult CheckHashStability(List<KnowledgeRecord> current, List<KnowledgeRecord>? previous)
    {
        if (previous is null)
        {
            return CheckResult.Fail("Content hash stability", "there is no previous run to compare with. Run ingestion twice.");
        }

        Dictionary<string, string> before = previous
            .GroupBy(r => r.DocumentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().ContentHash, StringComparer.Ordinal);

        foreach (IGrouping<string, KnowledgeRecord> document in current.GroupBy(r => r.DocumentId, StringComparer.Ordinal))
        {
            if (!before.TryGetValue(document.Key, out string? hash))
            {
                return CheckResult.Fail("Content hash stability", $"document '{document.Key}' was not in the previous run");
            }

            if (!string.Equals(hash, document.First().ContentHash, StringComparison.Ordinal))
            {
                return CheckResult.Fail("Content hash stability", $"document '{document.Key}' hashes differently than last run");
            }
        }

        return CheckResult.Pass("Content hash stability", $"all {before.Count} document hashes match the previous run");
    }

    private static List<KnowledgeRecord> Read(string path) =>
        JsonSerializer.Deserialize<List<KnowledgeRecord>>(File.ReadAllText(path))
        ?? throw new InvalidDataException($"'{path}' does not contain knowledge records.");

    internal sealed record CheckResult(string Name, bool Passed, string Detail)
    {
        public static CheckResult Pass(string name, string detail) => new(name, true, detail);

        public static CheckResult Fail(string name, string detail) => new(name, false, detail);
    }
}