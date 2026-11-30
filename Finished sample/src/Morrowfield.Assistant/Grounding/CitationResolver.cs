using System.Text.RegularExpressions;
using Morrowfield.Retrieval;

namespace Morrowfield.Assistant.Grounding;

/// <summary>
/// Turns the markers in a generated answer into citations, using only the sources supplied for it.
/// </summary>
/// <remarks>
/// The model never supplies a title, a section, or a link. It can only point at a marker, and the
/// citation fields come from the indexed metadata of the record behind that marker.
/// </remarks>
public static partial class CitationResolver
{
    public static CitationResolution Resolve(string answer, EvidenceSet evidence)
    {
        Dictionary<string, EvidenceSource> allowList =
            evidence.Sources.ToDictionary(source => source.Marker, StringComparer.Ordinal);

        List<Citation> citations = [];
        int rejected = 0;

        foreach (Match match in MarkerPattern().Matches(answer))
        {
            foreach (string marker in match.Groups["ids"].Value.Split(',', StringSplitOptions.TrimEntries))
            {
                // Only an id we supplied can become a citation. Anything else came from the model alone.
                if (!allowList.TryGetValue(marker, out EvidenceSource? source))
                {
                    rejected++;
                    continue;
                }

                if (citations.All(citation => citation.Marker != marker))
                {
                    RetrievedRecord record = source.Record;
                    citations.Add(new Citation(marker, record.Title, record.Section, record.Revision, record.SourceUri));
                }
            }
        }

        return new CitationResolution(citations, rejected);
    }

    [GeneratedRegex(@"\[(?<ids>\s*\d{1,2}(?:\s*,\s*\d{1,2})*\s*)\]")]
    private static partial Regex MarkerPattern();
}

/// <summary>
/// One citation, resolved from trusted indexed metadata.
/// </summary>
public sealed record Citation(string Marker, string Title, string Section, int Revision, string SourceUri);

/// <param name="RejectedMarkerCount">Markers in the answer that matched no supplied source.</param>
public sealed record CitationResolution(IReadOnlyList<Citation> Citations, int RejectedMarkerCount);
