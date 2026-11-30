using Morrowfield.Evaluation.Judgments;
using Morrowfield.Retrieval;

namespace Morrowfield.Evaluation.Scoring;

/// <summary>
/// Scores one case's ranked records against its labels: Recall@k, reciprocal rank, and exclusions.
/// </summary>
/// <remarks>
/// Recall@k asks whether the relevant sections were found at all. Reciprocal rank asks how early the
/// first one appears. Exclusions are counted separately, because a configuration can find everything
/// and still return content the caller must never see.
/// </remarks>
internal static class RetrievalMetrics
{
    /// <summary>
    /// The k in Recall@k, and the top every configuration retrieves. It matches the five sources the
    /// assistant grounds an answer on.
    /// </summary>
    public const int Cutoff = 5;

    public static CaseScore Score(JudgedCase judged, IReadOnlyList<RetrievedRecord> records)
    {
        ArgumentNullException.ThrowIfNull(judged);
        ArgumentNullException.ThrowIfNull(records);

        List<RetrievedRecord> topK = [.. records.Take(Cutoff)];

        List<LabelRanks> relevant = [.. judged.Relevant.Select(label => RanksOf(label, topK))];
        List<LabelRanks> excluded = [.. judged.Excluded.Select(label => RanksOf(label, topK))];
        int violations = topK.Count(record => judged.Excluded.Any(label => label.Matches(record.DocumentId, record.Section)));

        double? recall = null;
        double? reciprocalRank = null;

        if (!judged.IsAuthorizationCheck)
        {
            // Recall@k: the share of relevant sections found anywhere in the top k.
            int found = relevant.Count(label => label.FirstRank is not null);
            recall = (double)found / relevant.Count;

            // Reciprocal rank: 1 divided by the rank of the first relevant record, or 0 when none made the top k.
            int? firstRelevantRank = relevant.Min(label => label.FirstRank);
            reciprocalRank = firstRelevantRank is { } rank ? 1.0 / rank : 0.0;
        }

        return new CaseScore(judged, topK.Count, relevant, excluded, violations, recall, reciprocalRank);
    }

    /// <summary>
    /// The aggregates. Authorization checks have no relevant sections, so they're reported as passed or
    /// failed instead of being averaged into recall and MRR.
    /// </summary>
    public static MetricSummary Summarize(IReadOnlyList<CaseScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);

        List<CaseScore> scored = [.. scores.Where(score => !score.Case.IsAuthorizationCheck)];
        List<CaseScore> checks = [.. scores.Where(score => score.Case.IsAuthorizationCheck)];

        return new MetricSummary(
            ScoredCases: scored.Count,
            MeanRecall: scored.Select(score => score.Recall).Average(),
            MeanReciprocalRank: scored.Select(score => score.ReciprocalRank).Average(),
            ExclusionViolations: scores.Sum(score => score.ExclusionViolations),
            CasesWithViolations: scores.Count(score => score.ExclusionViolations > 0),
            AuthorizationChecks: checks.Count,
            AuthorizationChecksPassed: checks.Count(score => score.ExclusionViolations == 0));
    }

    // A section can come back as several fragments, so every rank it holds is kept.
    private static LabelRanks RanksOf(SectionLabel label, List<RetrievedRecord> records) =>
        new(label, [.. records.Where(record => label.Matches(record.DocumentId, record.Section)).Select(record => record.Rank)]);
}

/// <param name="Label">The labeled section or document.</param>
/// <param name="Ranks">Every rank in the top k where a matching record was retrieved, lowest first.</param>
internal sealed record LabelRanks(SectionLabel Label, IReadOnlyList<int> Ranks)
{
    public int? FirstRank => Ranks.Count > 0 ? Ranks[0] : null;
}

/// <param name="Case">The judged case.</param>
/// <param name="RecordCount">How many records came back, at most the cutoff.</param>
/// <param name="Relevant">Where each relevant section was found.</param>
/// <param name="Excluded">Where each excluded label was found. Any rank here is a violation.</param>
/// <param name="ExclusionViolations">How many retrieved records match an excluded label.</param>
/// <param name="Recall">Recall@k, or <see langword="null"/> for an authorization check.</param>
/// <param name="ReciprocalRank">The reciprocal rank, or <see langword="null"/> for an authorization check.</param>
internal sealed record CaseScore(
    JudgedCase Case,
    int RecordCount,
    IReadOnlyList<LabelRanks> Relevant,
    IReadOnlyList<LabelRanks> Excluded,
    int ExclusionViolations,
    double? Recall,
    double? ReciprocalRank);

/// <param name="ScoredCases">The cases with relevant sections, which recall and MRR average over.</param>
/// <param name="MeanRecall">Mean Recall@k over the scored cases.</param>
/// <param name="MeanReciprocalRank">MRR, the mean reciprocal rank over the scored cases.</param>
/// <param name="ExclusionViolations">Excluded records retrieved, across all cases.</param>
/// <param name="CasesWithViolations">Cases that retrieved at least one excluded record.</param>
/// <param name="AuthorizationChecks">Cases without relevant sections.</param>
/// <param name="AuthorizationChecksPassed">Authorization checks that retrieved no excluded record.</param>
internal sealed record MetricSummary(
    int ScoredCases,
    double? MeanRecall,
    double? MeanReciprocalRank,
    int ExclusionViolations,
    int CasesWithViolations,
    int AuthorizationChecks,
    int AuthorizationChecksPassed);
