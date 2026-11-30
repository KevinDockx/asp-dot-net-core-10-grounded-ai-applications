using System.Globalization;
using Morrowfield.Evaluation.Judgments;

namespace Morrowfield.Evaluation.Scoring;

/// <summary>
/// Prints validation and evaluation results: labels, ranks, metrics, and diagnostics. Query text,
/// filter values, and retrieved content are never printed.
/// </summary>
/// <remarks>
/// Numbers are formatted with the invariant culture, so a report reads the same on every machine.
/// </remarks>
internal static class EvaluationReport
{
    private const int K = RetrievalMetrics.Cutoff;
    private const int KeyWidth = 30;
    private const int NameWidth = 21;
    private const int CellWidth = 8;

    public static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("Evaluation commands:");
        writer.WriteLine("  validate                     Check the judgments, then their snapshot and labels in both prepared indexes");
        writer.WriteLine("  evaluate [--config <name>]   Score one named configuration, baseline by default");
        writer.WriteLine("  evaluate --all               Score every named configuration in order, and compare them");
        writer.WriteLine();
        writer.WriteLine($"  Configurations : {string.Join(", ", RetrievalConfiguration.All.Select(configuration => configuration.Name))}");
        writer.WriteLine($"  Judgments      : {JudgmentSet.DisplayPath}, cutoff k = {K}");
    }

    /// <summary>
    /// Written before any configuration or service is checked, so it confirms the judgments offline.
    /// </summary>
    public static void WriteHeader(EvaluationCommand command)
    {
        JudgmentSet judgments = command.Judgments;

        Console.WriteLine("Morrowfield retrieval evaluation");
        Console.WriteLine();
        Console.WriteLine($"  Judgments  : {JudgmentSet.DisplayPath}, version {judgments.Version}");
        Console.WriteLine($"  Cases      : {Count(judgments.Cases.Count, "case", "cases")}, {Count(judgments.Labels.Count, "label", "labels")}, shape checked");

        if (command.Configurations.Count > 0)
        {
            Console.WriteLine($"  Running    : {string.Join(", ", command.Configurations.Select(configuration => configuration.Name))}, k = {K}");
        }
    }

    public static void WriteMissingIndex(PreparedIndex index)
    {
        string profile = index.Chunking == ChunkingProfile.SplitSections ? "--profile split-sections " : string.Empty;

        Console.Error.WriteLine();
        Console.Error.WriteLine(
            $"Index '{index.Name}' was not found. Build it with Morrowfield.Ingestion first, using {profile}--create-index and then {profile}--index.");
    }

    public static void WriteValidation(IReadOnlyList<IndexValidation> validations, JudgmentSet judgments)
    {
        foreach (IndexValidation validation in validations)
        {
            Console.WriteLine();
            Console.WriteLine($"  Index {validation.IndexName}");

            Console.WriteLine("    Snapshot");
            foreach (SnapshotCheck check in validation.Snapshot)
            {
                string expected = $"{check.Expected.DocumentId}, revision {check.Expected.Revision}";
                Console.WriteLine($"    {PassFail(check.Passed)}  {expected,-KeyWidth} {DescribeSnapshotCheck(check)}");
            }

            Console.WriteLine("    Labels");
            foreach (LabelResolution resolution in validation.Labels)
            {
                Console.WriteLine($"    {PassFail(resolution.Resolved)}  {ResolvedTo(resolution),-KeyWidth} {DescribeResolution(resolution, judgments)}");
            }

            int notChecked = validation.ExpectedLabelCount - validation.Labels.Count;
            if (notChecked > 0)
            {
                Console.WriteLine($"    FAIL  {notChecked} of {validation.ExpectedLabelCount} labels were not checked against this index.");
            }
        }

        Console.WriteLine();

        int failures = validations.Sum(validation => validation.FailureCount);
        Console.WriteLine(failures == 0
            ? $"Every label resolves and the snapshot matches in {Count(validations.Count, "index", "indexes")}."
            : $"{Count(failures, "check", "checks")} failed. Fix them before evaluating.");
    }

    public static void WriteValidationSummary(IReadOnlyList<IndexValidation> validations)
    {
        foreach (IndexValidation validation in validations)
        {
            Console.WriteLine(validation.Passed
                ? $"  Index      : {validation.IndexName}, snapshot matches, {validation.Labels.Count} of {validation.ExpectedLabelCount} labels resolve"
                : $"  Index      : {validation.IndexName}, {Count(validation.FailureCount, "failed check", "failed checks")}");
        }

        Console.WriteLine();

        if (validations.Any(validation => !validation.Passed))
        {
            Console.Error.WriteLine("Nothing was scored, because a label that doesn't resolve would count as not found. Run validate to see each failed check.");
        }
    }

    /// <summary>
    /// One configuration in detail: per-case ranks, then the aggregates, then the diagnostics.
    /// </summary>
    public static void WriteRun(ConfigurationRun run, JudgmentSet judgments)
    {
        RetrievalConfiguration configuration = run.Configuration;

        Console.WriteLine($"  Configuration {configuration.Name}");
        Console.WriteLine();

        foreach (CaseResult result in run.Cases)
        {
            WriteCase(result.Score);
        }

        MetricSummary summary = run.Summary;
        string scoredCases = Count(summary.ScoredCases, "scored case", "scored cases");

        Console.WriteLine($"  Results at k = {K}");
        WriteResult($"Mean Recall@{K}", $"{Metric(summary.MeanRecall)} over {scoredCases}");
        WriteResult("MRR", $"{Metric(summary.MeanReciprocalRank)} over {scoredCases}");
        WriteResult("Exclusion violations", $"{Count(summary.ExclusionViolations, "record", "records")} in {Count(summary.CasesWithViolations, "case", "cases")}");
        WriteResult("Authorization checks", $"{summary.AuthorizationChecksPassed} of {summary.AuthorizationChecks} passed");
        Console.WriteLine();

        Console.WriteLine("  Diagnostics, not relevance");
        WriteDiagnostic("Configuration", configuration.Name);
        WriteDiagnostic("Retrieval", $"hybrid, top {K}, filter {configuration.FilterDescription}, semantic ranking {OnOff(configuration.SemanticRanking)}");
        WriteDiagnostic("Index", run.IndexName);
        WriteDiagnostic("Snapshot", $"{DescribeSnapshot(judgments)}, confirmed in the index");
        WriteDiagnostic($"Recall@{K}", $"relevant sections in the top {K} / relevant sections, then the mean");
        WriteDiagnostic("MRR", $"1 / rank of the first relevant record, 0 if none is in the top {K}, then the mean");
        WriteDiagnostic("Not scored", "cases without relevant labels are authorization checks");
        WriteDiagnostic("Answers", "none generated; the run ends at ranked records");

        for (int i = 0; i < run.Cases.Count; i++)
        {
            JudgedCase judged = run.Cases[i].Score.Case;
            string latency = $"{judged.Id,-6} {judged.Caller.User,-7} {Milliseconds(run.Cases[i].Retrieval.TotalLatency),8}";
            WriteDiagnostic(i == 0 ? "Latency" : string.Empty, latency, separator: i == 0);
        }

        WriteDiagnostic(string.Empty, $"{"total",-14} {Milliseconds(run.TotalLatency),8}", separator: false);
    }

    /// <summary>
    /// Every configuration side by side: one table per metric, then the diagnostics.
    /// </summary>
    public static void WriteComparison(IReadOnlyList<ConfigurationRun> runs, JudgmentSet judgments)
    {
        IReadOnlyList<JudgedCase> cases = judgments.Cases;

        Console.WriteLine("  Each configuration changes one thing from the one above it. Cases, labels, and snapshot stay fixed.");
        Console.WriteLine();

        WriteTable($"Recall@{K}", "mean", cases, runs,
            score => score.Case.IsAuthorizationCheck ? "-" : Metric(score.Recall),
            summary => Metric(summary.MeanRecall));

        WriteTable("Reciprocal rank", "MRR", cases, runs,
            score => score.Case.IsAuthorizationCheck ? "-" : Metric(score.ReciprocalRank),
            summary => Metric(summary.MeanReciprocalRank));

        WriteTable("Excluded records", "total", cases, runs,
            score => score.ExclusionViolations.ToString(CultureInfo.InvariantCulture),
            summary => summary.ExclusionViolations.ToString(CultureInfo.InvariantCulture));

        List<string> authorizationChecks = [.. cases.Where(judged => judged.IsAuthorizationCheck).Select(judged => judged.Name)];
        if (authorizationChecks.Count > 0)
        {
            Console.WriteLine($"  Authorization checks ({string.Join(", ", authorizationChecks)}) pass when their excluded count is 0.");
            Console.WriteLine();
        }

        Console.WriteLine($"  {"Diagnostics",-NameWidth}{"index",-16}{"filter",-21}{"semantic",-10}{"latency",9}");
        foreach (ConfigurationRun run in runs)
        {
            RetrievalConfiguration configuration = run.Configuration;
            Console.WriteLine(
                $"  {configuration.Name,-NameWidth}{IndexLabel(configuration.Chunking),-16}{configuration.FilterDescription,-21}" +
                $"{OnOff(configuration.SemanticRanking),-10}{Milliseconds(run.TotalLatency),9}");
        }

        Console.WriteLine();

        IEnumerable<string> indexes = runs
            .DistinctBy(run => run.Configuration.Chunking)
            .Select(run => $"{IndexLabel(run.Configuration.Chunking)} = {run.IndexName}");
        List<string> semantic = [.. runs.Where(run => run.Configuration.SemanticRanking).Select(run => run.Configuration.Name)];

        Console.WriteLine($"  Indexes  : {string.Join(", ", indexes)}");
        Console.WriteLine(semantic.Count == 0
            ? $"  Cost     : every configuration sends {cases.Count} query embeddings per run, and none uses the semantic ranker"
            : $"  Cost     : every configuration sends {cases.Count} query embeddings per run; {string.Join(", ", semantic)} also sends {cases.Count} billed semantic ranker requests");
        Console.WriteLine("  Latency  : total per run, a diagnostic only; the first configuration includes one-time first-request costs");
        Console.WriteLine();
        Console.WriteLine("Run evaluate --config <name> to see the ranks behind any row.");
    }

    private static void WriteCase(CaseScore score)
    {
        JudgedCase judged = score.Case;
        string records = Count(score.RecordCount, "record", "records");
        string excluded = Count(score.ExclusionViolations, "excluded record", "excluded records");

        string outcome = judged.IsAuthorizationCheck
            ? (score.ExclusionViolations == 0 ? "authorization check PASS" : $"authorization check FAIL, {excluded}")
            : $"Recall@{K} {Metric(score.Recall)}   RR {Metric(score.ReciprocalRank)}   {excluded}";

        Console.WriteLine($"  {judged.Id,-6} {judged.Caller.User,-7} {records,-12} {outcome}");

        foreach (LabelRanks label in score.Relevant)
        {
            Console.WriteLine($"           relevant  {DescribeRanks(label, "not found"),-12} {DescribeLabel(label.Label)}");
        }

        foreach (LabelRanks label in score.Excluded)
        {
            Console.WriteLine($"           excluded  {DescribeRanks(label, "none"),-12} {DescribeLabel(label.Label)}");
        }

        Console.WriteLine();
    }

    private static void WriteTable(
        string title,
        string aggregateName,
        IReadOnlyList<JudgedCase> cases,
        IReadOnlyList<ConfigurationRun> runs,
        Func<CaseScore, string> cell,
        Func<MetricSummary, string> aggregate)
    {
        Console.WriteLine($"  {title,-NameWidth}{string.Concat(cases.Select(judged => $"{judged.Id,-CellWidth}"))}{aggregateName}");
        Console.WriteLine($"  {string.Empty,-NameWidth}{string.Concat(cases.Select(judged => $"{judged.Caller.User,-CellWidth}"))}".TrimEnd());

        foreach (ConfigurationRun run in runs)
        {
            Console.WriteLine($"  {run.Configuration.Name,-NameWidth}{string.Concat(run.Cases.Select(result => $"{cell(result.Score),-CellWidth}"))}{aggregate(run.Summary)}");
        }

        Console.WriteLine();
    }

    private static void WriteResult(string name, string value) =>
        Console.WriteLine($"    {name,-20} : {value}");

    private static void WriteDiagnostic(string name, string value, bool separator = true) =>
        Console.WriteLine($"    {name,-13} {(separator ? ":" : " ")} {value}");

    private static string DescribeSnapshotCheck(SnapshotCheck check)
    {
        string records = Count(check.RecordCount, "record", "records");

        if (check.RecordCount == 0)
        {
            return "no records. Index the document, or remove it from the snapshot and its labels.";
        }

        return check.Passed
            ? records
            : $"{records} at revision {string.Join(" and ", check.Revisions)}. Reindex the current source, or update the snapshot and review its labels.";
    }

    private static string ResolvedTo(LabelResolution resolution) => resolution.ChunkIds.Count switch
    {
        0 => $"{resolution.Label.DocumentId}, no record",
        1 => resolution.ChunkIds[0],
        int count => $"{resolution.Label.DocumentId}, {count} records"
    };

    private static string DescribeResolution(LabelResolution resolution, JudgmentSet judgments)
    {
        string target = resolution.Label.Section ?? "whole document";
        if (resolution.Resolved)
        {
            return target;
        }

        IEnumerable<string> usedBy = judgments.Cases
            .Where(judged => judged.Relevant.Contains(resolution.Label) || judged.Excluded.Contains(resolution.Label))
            .Select(judged => judged.Name);

        string fix = resolution.Label.Section is null
            ? "No indexed record has this document; see the snapshot checks above"
            : "No indexed record has this section. Copy the exact Section from the inspection output, then fix the label";

        return $"{target}. {fix} (used by {string.Join(", ", usedBy)}).";
    }

    private static string DescribeSnapshot(JudgmentSet judgments) =>
        string.Join(", ", judgments.Snapshot.Documents.Select(document => $"{document.DocumentId} r{document.Revision}"));

    private static string DescribeLabel(SectionLabel label) =>
        $"{label.DocumentId,-13} {label.Section ?? "whole document"}";

    private static string DescribeRanks(LabelRanks label, string none) =>
        label.Ranks.Count == 0 ? none : $"rank {string.Join(", ", label.Ranks)}";

    private static string IndexLabel(ChunkingProfile chunking) =>
        chunking == ChunkingProfile.SplitSections ? "split-sections" : "structural";

    private static string Metric(double? value) =>
        value?.ToString("F2", CultureInfo.InvariantCulture) ?? "n/a";

    private static string Milliseconds(TimeSpan latency) =>
        $"{latency.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms";

    private static string OnOff(bool value) => value ? "on" : "off";

    private static string PassFail(bool passed) => passed ? "PASS" : "FAIL";

    private static string Count(int count, string singular, string plural) =>
        count == 1 ? $"1 {singular}" : $"{count} {plural}";
}
