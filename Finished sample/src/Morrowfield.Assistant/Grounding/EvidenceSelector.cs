using Morrowfield.Assistant.Configuration;
using Morrowfield.Retrieval;

namespace Morrowfield.Assistant.Grounding;

/// <summary>
/// Applies the evidence rule and the context bounds to the authorized records, in rank order.
/// </summary>
public static class EvidenceSelector
{
    public static EvidenceSet Select(IReadOnlyList<RetrievedRecord> records, GroundingOptions options)
    {
        List<EvidenceSource> sources = [];
        List<EvidenceDecision> decisions = [];
        int characters = 0;

        foreach (RetrievedRecord record in records)
        {
            EvidenceStatus status;

            // Without a reranker score the evidence rule can't be checked, so the record isn't used.
            if (record.RerankerScore is null)
            {
                status = EvidenceStatus.NoRerankerScore;
            }
            else if (record.RerankerScore < options.MinimumRerankerScore)
            {
                status = EvidenceStatus.BelowThreshold;
            }
            else if (sources.Count == options.MaxSources || characters + record.Content.Length > options.MaxContextCharacters)
            {
                status = EvidenceStatus.OverBudget;
            }
            else
            {
                var source = new EvidenceSource((sources.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), record);
                sources.Add(source);
                characters += record.Content.Length;
                decisions.Add(new EvidenceDecision(record, EvidenceStatus.Used, source.Marker));
                continue;
            }

            decisions.Add(new EvidenceDecision(record, status, Marker: null));
        }

        string? reasonCode = sources.Count > 0
            ? null
            : records.Count == 0 ? ReasonCodes.NoAuthorizedResults : ReasonCodes.BelowEvidenceThreshold;

        return new EvidenceSet(sources, decisions, characters, reasonCode);
    }
}

/// <summary>
/// The records that became sources, and what happened to every retrieved record.
/// </summary>
/// <param name="ReasonCode">Why there are no sources, or <see langword="null"/> when there are.</param>
public sealed record EvidenceSet(
    IReadOnlyList<EvidenceSource> Sources,
    IReadOnlyList<EvidenceDecision> Decisions,
    int ContentCharacters,
    string? ReasonCode);

/// <summary>
/// One supplied source. The model sees only the marker; the record stays on the server.
/// </summary>
public sealed record EvidenceSource(string Marker, RetrievedRecord Record);

public sealed record EvidenceDecision(RetrievedRecord Record, EvidenceStatus Status, string? Marker);

public enum EvidenceStatus
{
    Used,
    BelowThreshold,
    NoRerankerScore,
    OverBudget
}

/// <summary>
/// Safe reason codes. They name what happened, never what was asked or found.
/// </summary>
public static class ReasonCodes
{
    public const string NoAuthorizedResults = "no-authorized-results";

    public const string BelowEvidenceThreshold = "below-evidence-threshold";
}
