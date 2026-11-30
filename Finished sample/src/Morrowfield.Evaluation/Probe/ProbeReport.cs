using System.Globalization;
using System.Text.RegularExpressions;
using Morrowfield.Knowledge;
using Morrowfield.Retrieval;

namespace Morrowfield.Evaluation.Probe;

/// <summary>
/// Prints probe results: identity, scores, applicability, authorization data, citation metadata, and
/// timings. Chunk content is never printed.
/// </summary>
internal static partial class ProbeReport
{
    private const string GroupsNote = "not applied here, group authorization belongs to the authenticated request path";
    private const int LabelWidth = 19;
    private const int ScoreWidth = 7;

    public static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Morrowfield retrieval probe");
        writer.WriteLine();
        writer.WriteLine("Usage, from the solution folder:");
        writer.WriteLine("  dotnet run --project src\\Morrowfield.Evaluation -- <command>");
        writer.WriteLine();
        writer.WriteLine("Commands:");
        writer.WriteLine("  retrieve \"<query>\" [--mode <mode>] [--plant <plant>] [--top <n>]");
        writer.WriteLine("  compare  \"<query>\" --modes <mode>,<mode>[,<mode>] [--plant <plant>] [--top <n>]");
        writer.WriteLine();
        writer.WriteLine("  Modes  : vector, keyword, hybrid (default), hybrid-semantic");
        writer.WriteLine($"  Plants : {string.Join(" or ", ApplicabilityFilter.KnownPlants)}, keeps only {ApplicabilityFilter.CurrentStatus} content for that plant. Omit for no filter.");
        writer.WriteLine($"  Top    : 1 to {RetrievalRequest.MaxTop}, default {RetrievalRequest.DefaultTop}");
    }

    public static void WriteRetrieval(RetrievalResult result, string semanticConfigurationName)
    {
        Console.WriteLine();
        Console.WriteLine($"  Request    : {result.RequestId}");
        Console.WriteLine($"  Mode       : {DescribeMode(result, semanticConfigurationName)}, top {result.Top}");
        Console.WriteLine($"  Filter     : {result.FilterExpression ?? "none"}");
        Console.WriteLine($"  Groups     : {GroupsNote}");
        Console.WriteLine();

        if (result.Records.Count == 0)
        {
            Console.WriteLine("  No records matched.");
        }

        foreach (RetrievedRecord record in result.Records)
        {
            Console.WriteLine($"  {record.Rank,2}  {FormatScore(record, result.SemanticRanking)}  {record.ChunkId}  {record.Section}");
            Console.WriteLine($"      {record.PlantId} | {record.DocumentStatus} | revision {record.Revision} | groups {string.Join(",", record.AllowedGroupIds)}");
            Console.WriteLine($"      {record.SourceUri}");
        }

        WriteMissingRerankerScores(result);

        Console.WriteLine();
        Console.WriteLine(result.EmbeddingLatency is { } embeddingLatency
            ? $"  Embedding  : 1 request, {KnowledgeRecord.ContentVectorDimensions} dimensions, {Milliseconds(embeddingLatency)}"
            : "  Embedding  : none, keyword mode");
        Console.WriteLine($"  Search     : {Milliseconds(result.SearchLatency)}");
        Console.WriteLine($"  Total      : {Milliseconds(result.TotalLatency)}");
    }

    public static void WriteComparisonHeader(ProbeCommand command, string semanticConfigurationName)
    {
        RetrievalRequest request = command.Requests[0];

        Console.WriteLine($"  Compare    : {string.Join(", ", command.Settings.Select(s => s.Name))}, top {request.Top}");
        Console.WriteLine($"  Filter     : {request.Applicability?.ToODataFilter() ?? "none"}");
        Console.WriteLine($"  Groups     : {GroupsNote}");

        if (command.Settings.Any(s => s.SemanticRanking))
        {
            Console.WriteLine($"  Semantic   : configuration '{semanticConfigurationName}', reranker scores shown");
        }

        Console.WriteLine();
    }

    /// <summary>
    /// One column per setting, so the same record can be followed across modes by its label.
    /// </summary>
    public static void WriteComparison(IReadOnlyList<ProbeSetting> settings, IReadOnlyList<RetrievalResult> results)
    {
        const int cellWidth = LabelWidth + 1 + ScoreWidth;

        Console.WriteLine();
        Console.WriteLine($"   #  {string.Join("  ", settings.Select(s => s.Name.PadRight(cellWidth)))}".TrimEnd());

        int rows = results.Max(r => r.Records.Count);
        for (int row = 0; row < rows; row++)
        {
            IEnumerable<string> cells = results.Select(result => row < result.Records.Count
                ? $"{Label(result.Records[row]),-LabelWidth} {FormatScore(result.Records[row], result.SemanticRanking)}"
                : new string(' ', cellWidth));

            Console.WriteLine($"  {row + 1,2}  {string.Join("  ", cells)}".TrimEnd());
        }

        if (rows == 0)
        {
            Console.WriteLine("      No records matched.");
        }

        foreach (RetrievalResult result in results)
        {
            WriteMissingRerankerScores(result);
        }

        Console.WriteLine();
        for (int i = 0; i < settings.Count; i++)
        {
            RetrievalResult result = results[i];
            string embedding = result.EmbeddingLatency is { } latency ? Milliseconds(latency) : "none";

            Console.WriteLine(
                $"  {settings[i].Name,-15}  request {result.RequestId}  embedding {embedding,7}  " +
                $"search {Milliseconds(result.SearchLatency),7}  total {Milliseconds(result.TotalLatency),7}");
        }
    }

    private static string DescribeMode(RetrievalResult result, string semanticConfigurationName) =>
        result.SemanticRanking
            ? $"{result.Mode}, semantic ranking with '{semanticConfigurationName}', reranker scores"
            : $"{result.Mode}";

    /// <summary>
    /// A short record label: the document and its section number, or "intro" for the text before the
    /// first section, which carries the document title as its section.
    /// </summary>
    private static string Label(RetrievedRecord record)
    {
        if (string.Equals(record.Section, record.Title, StringComparison.Ordinal))
        {
            return $"{record.DocumentId} intro";
        }

        Match section = SectionNumber().Match(record.Section);
        return section.Success
            ? $"{record.DocumentId} S{section.Groups[1].Value}"
            : record.DocumentId;
    }

    // Semantic ranking replaces the order, so its reranker score is the one that explains the rank.
    // A missing reranker score is shown as such, never replaced by the hybrid score.
    private static string FormatScore(RetrievedRecord record, bool semanticRanking)
    {
        double? score = semanticRanking ? record.RerankerScore : record.Score;
        return score is { } value
            ? value.ToString("F4", CultureInfo.InvariantCulture).PadLeft(ScoreWidth)
            : (semanticRanking ? "n/a" : "-").PadLeft(ScoreWidth);
    }

    private static void WriteMissingRerankerScores(RetrievalResult result)
    {
        int missing = result.SemanticRanking ? result.Records.Count(r => r.RerankerScore is null) : 0;
        if (missing > 0)
        {
            Console.WriteLine($"  Semantic ranking returned no reranker score for {missing} of {result.Records.Count} records;");
            Console.WriteLine("  those keep their hybrid order. Check the semantic ranker plan and free-request allowance.");
        }
    }

    private static string Milliseconds(TimeSpan latency) => $"{latency.TotalMilliseconds:F0} ms";

    [GeneratedRegex(@"^Section (\d+)\b")]
    private static partial Regex SectionNumber();
}