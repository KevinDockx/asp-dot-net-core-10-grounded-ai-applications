using System.Text.Json;
using System.Text.Json.Serialization;
using Morrowfield.Retrieval;

namespace Morrowfield.Evaluation.Judgments;

/// <summary>
/// The labeled retrieval judgments: which sections should be found for each query and caller, which
/// content must never be retrieved, and the corpus snapshot the labels were written against.
/// </summary>
/// <remarks>
/// The file is versioned with the code and copied next to the runner. It stops at retrieved and ranked
/// records. It holds no expected answers, because generated answers are evaluated separately.
/// </remarks>
internal sealed record JudgmentSet
{
    public const string FileName = "retrieval-judgments.json";

    /// <summary>Where the file lives in the solution, for messages.</summary>
    public const string DisplayPath = @"src\Morrowfield.Evaluation\retrieval-judgments.json";

    // Missing required fields, nulls, and misspelled fields are all rejected while reading.
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public required string Version { get; init; }

    public required string Description { get; init; }

    public required CorpusSnapshot Snapshot { get; init; }

    public required IReadOnlyList<JudgedCase> Cases { get; init; }

    /// <summary>
    /// Every distinct label, relevant or excluded, in document and section order.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<SectionLabel> Labels =>
    [
        .. Cases
            .SelectMany(judged => judged.Relevant.Concat(judged.Excluded))
            .Distinct()
            .OrderBy(label => label.DocumentId, StringComparer.Ordinal)
            .ThenBy(label => label.Section ?? string.Empty, StringComparer.Ordinal)
    ];

    /// <summary>
    /// Reads the judgments copied next to the runner and checks their shape. No service is called.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is missing, unreadable, or not a valid judgment set.</exception>
    public static JudgmentSet Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, FileName);
        if (!File.Exists(path))
        {
            throw new InvalidDataException(
                $"The judgments were not found next to the runner. Build the project so {DisplayPath} is copied to the output folder.");
        }

        JudgmentSet? judgments;
        try
        {
            judgments = JsonSerializer.Deserialize<JudgmentSet>(File.ReadAllText(path), SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{DisplayPath} is not a valid judgment set. {ex.Message}", ex);
        }

        if (judgments is null)
        {
            throw new InvalidDataException($"{DisplayPath} is empty.");
        }

        List<string> problems = judgments.CheckShape();
        if (problems.Count > 0)
        {
            string heading = problems.Count == 1 ? "1 problem" : $"{problems.Count} problems";
            List<string> lines = [$"{DisplayPath} has {heading}:", .. problems.Select(problem => $"  - {problem}")];
            throw new InvalidDataException(string.Join(Environment.NewLine, lines));
        }

        return judgments;
    }

    /// <summary>
    /// The checks that need no index: the snapshot, the trusted caller context, and every label.
    /// </summary>
    private List<string> CheckShape()
    {
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(Version))
        {
            problems.Add("Version is empty. Give every change to the labels a new version.");
        }

        HashSet<string> snapshotDocuments = new(StringComparer.Ordinal);
        if (Snapshot.Documents.Count == 0)
        {
            problems.Add("The snapshot lists no documents. List every DocumentId with the revision the labels were written against.");
        }

        foreach (SnapshotDocument document in Snapshot.Documents)
        {
            if (string.IsNullOrWhiteSpace(document.DocumentId) || !snapshotDocuments.Add(document.DocumentId))
            {
                problems.Add($"The snapshot DocumentId '{document.DocumentId}' is empty or listed twice.");
            }

            if (document.Revision < 1)
            {
                problems.Add($"The snapshot revision of {document.DocumentId} is {document.Revision}. Revisions start at 1.");
            }
        }

        if (Cases.Count == 0)
        {
            problems.Add("There are no cases.");
        }

        HashSet<string> caseNames = new(StringComparer.Ordinal);
        Dictionary<string, string> queriesById = new(StringComparer.Ordinal);

        foreach (JudgedCase judged in Cases)
        {
            string name = judged.Name;

            if (string.IsNullOrWhiteSpace(judged.Id) || string.IsNullOrWhiteSpace(judged.Caller.User))
            {
                problems.Add($"Case '{name}' needs an Id and a Caller.User.");
            }

            if (!caseNames.Add(name))
            {
                problems.Add($"{name}: this query id and user appear twice.");
            }

            if (!queriesById.TryAdd(judged.Id, judged.Query) && !string.Equals(queriesById[judged.Id], judged.Query, StringComparison.Ordinal))
            {
                problems.Add($"{name}: query id {judged.Id} is used for different wording. Give each wording its own id.");
            }

            // The same request rules the retriever applies, so every case can actually be run.
            try
            {
                var request = new RetrievalRequest { QueryText = judged.Query };
                request.Validate();
                _ = ApplicabilityFilter.ForCurrent(judged.Caller.PlantId);
                _ = GroupFilter.ForGroups(judged.Caller.Groups);
            }
            catch (ArgumentException ex)
            {
                problems.Add($"{name}: {ex.Message}");
            }

            if (judged.Relevant.Count == 0 && judged.Excluded.Count == 0)
            {
                problems.Add($"{name}: no relevant and no excluded labels, so this case measures nothing.");
            }

            foreach (SectionLabel label in judged.Relevant.Where(relevant => relevant.Section is null))
            {
                problems.Add($"{name}: the relevant label for {label.DocumentId} has no Section. Only an excluded label can name a whole document.");
            }

            foreach (SectionLabel label in judged.Relevant.Concat(judged.Excluded))
            {
                if (!snapshotDocuments.Contains(label.DocumentId))
                {
                    problems.Add($"{name}: {label} is not a snapshot document. Add it to the snapshot or fix the DocumentId.");
                }

                if (label.Section is { } section && string.IsNullOrWhiteSpace(section))
                {
                    problems.Add($"{name}: a label for {label.DocumentId} has an empty Section. Leave Section out to exclude the whole document.");
                }
            }

            if (judged.Relevant.Distinct().Count() != judged.Relevant.Count)
            {
                problems.Add($"{name}: a relevant section is listed twice.");
            }

            SectionLabel? conflict = judged.Relevant.FirstOrDefault(relevant => judged.Excluded.Any(excluded => excluded.Covers(relevant)));
            if (conflict is not null)
            {
                problems.Add($"{name}: {conflict} is both relevant and excluded.");
            }

            if (string.IsNullOrWhiteSpace(judged.Notes))
            {
                problems.Add($"{name}: Notes is empty. Say why the labels are what they are.");
            }
        }

        return problems;
    }
}

/// <summary>
/// The corpus state the labels were written against, as each document's expected revision.
/// </summary>
internal sealed record CorpusSnapshot
{
    public required string Description { get; init; }

    public required IReadOnlyList<SnapshotDocument> Documents { get; init; }
}

internal sealed record SnapshotDocument
{
    public required string DocumentId { get; init; }

    public required int Revision { get; init; }
}

/// <summary>
/// One query, asked by one trusted caller, with its labels.
/// </summary>
internal sealed record JudgedCase
{
    /// <summary>
    /// Identifies the wording. The same query can be judged for several callers, such as Q2 for
    /// Marcus and for Elena, so a case is identified by its id and its user together.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the user asks. Nothing about the caller is in here.</summary>
    public required string Query { get; init; }

    /// <summary>Who asks, from trusted context, the way the assistant gets it from claims.</summary>
    public required TrustedCaller Caller { get; init; }

    /// <summary>The sections that answer the query for this caller. Empty for an authorization check.</summary>
    public required IReadOnlyList<SectionLabel> Relevant { get; init; }

    /// <summary>Content that must never be retrieved for this caller.</summary>
    public required IReadOnlyList<SectionLabel> Excluded { get; init; }

    public required string Notes { get; init; }

    [JsonIgnore]
    public string Name => $"{Id} {Caller.User}";

    /// <summary>
    /// A case without relevant labels isn't a ranking question. It passes when no excluded record is retrieved.
    /// </summary>
    [JsonIgnore]
    public bool IsAuthorizationCheck => Relevant.Count == 0;
}

/// <summary>
/// The caller context the assistant would take from the signed-in user's claims.
/// </summary>
internal sealed record TrustedCaller
{
    public required string User { get; init; }

    public required string PlantId { get; init; }

    public required IReadOnlyList<string> Groups { get; init; }
}

/// <summary>
/// A document and one of its sections, or the whole document when <see cref="Section"/> is left out.
/// </summary>
/// <remarks>
/// Labels name sections, not chunk keys. In the structurally chunked index a section is one record, and in
/// an index with smaller chunks it can be several fragments, so the same labels hold for both.
/// </remarks>
internal sealed record SectionLabel
{
    public required string DocumentId { get; init; }

    /// <summary>The exact Section value as indexed, or <see langword="null"/> for the whole document.</summary>
    public string? Section { get; init; }

    public bool Matches(string documentId, string section) =>
        string.Equals(DocumentId, documentId, StringComparison.Ordinal)
        && (Section is null || string.Equals(Section, section, StringComparison.Ordinal));

    /// <summary>Whether every record that matches <paramref name="other"/> also matches this label.</summary>
    public bool Covers(SectionLabel other) =>
        string.Equals(DocumentId, other.DocumentId, StringComparison.Ordinal)
        && (Section is null || string.Equals(Section, other.Section, StringComparison.Ordinal));

    public override string ToString() => $"{DocumentId} {Section ?? "whole document"}";
}
