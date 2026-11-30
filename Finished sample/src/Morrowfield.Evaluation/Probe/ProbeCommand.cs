using Morrowfield.Retrieval;

namespace Morrowfield.Evaluation.Probe;

/// <summary>
/// A parsed probe command line, turned into validated retrieval requests before any service is called.
/// </summary>
/// <param name="Name">The command, <c>retrieve</c> or <c>compare</c>.</param>
/// <param name="Settings">The named retrieval settings to run, in order.</param>
/// <param name="Requests">One validated request per setting, all with the same query, filter, and top.</param>
internal sealed record ProbeCommand(string Name, IReadOnlyList<ProbeSetting> Settings, IReadOnlyList<RetrievalRequest> Requests)
{
    public const string Retrieve = "retrieve";
    public const string Compare = "compare";

    public static bool IsKnown(string name) => name is Retrieve or Compare;

    /// <exception cref="ArgumentException">The command line or the resulting request is not valid.</exception>
    public static ProbeCommand Parse(string[] args)
    {
        string name = args[0];
        string? queryText = null;
        string? modes = null;
        string? plant = null;
        string? top = null;

        for (int i = 1; i < args.Length; i++)
        {
            string argument = args[i];

            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                queryText = queryText is null
                    ? argument
                    : throw new ArgumentException($"Unexpected argument '{argument}'. Put the query in quotes.");
                continue;
            }

            if (i + 1 >= args.Length)
            {
                throw new ArgumentException($"{argument} needs a value.");
            }

            string value = args[++i];
            switch (argument)
            {
                case "--mode" when name == Retrieve:
                case "--modes" when name == Compare:
                    modes = value;
                    break;
                case "--plant":
                    plant = value;
                    break;
                case "--top":
                    top = value;
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{argument}' for {name}.");
            }
        }

        if (queryText is null)
        {
            throw new ArgumentException($"The {name} command needs a query in quotes, such as {name} \"QC-1042\".");
        }

        if (name == Compare && modes is null)
        {
            throw new ArgumentException("The compare command needs --modes, such as --modes vector,keyword,hybrid.");
        }

        List<ProbeSetting> settings = name == Retrieve
            ? [ProbeSetting.Parse(modes ?? "hybrid")]
            : [.. modes!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ProbeSetting.Parse)];

        // Three columns keep the comparison table readable on one screen.
        if (name == Compare && settings.Count is < 2 or > 3)
        {
            throw new ArgumentException("Compare runs two or three settings, such as --modes vector,keyword,hybrid.");
        }

        if (settings.DistinctBy(s => s.Name).Count() != settings.Count)
        {
            throw new ArgumentException("Each setting can only be compared once.");
        }

        // The plant is a trusted applicability value. On the probe, the developer supplies it; in the
        // assistant, it comes from the signed-in user's claims. Either way it never comes from the query.
        ApplicabilityFilter? applicability = plant is null ? null : ApplicabilityFilter.ForCurrent(plant);

        int topValue = RetrievalRequest.DefaultTop;
        if (top is not null && !int.TryParse(top, out topValue))
        {
            throw new ArgumentException($"--top needs a whole number between 1 and {RetrievalRequest.MaxTop}.");
        }

        List<RetrievalRequest> requests = [];
        foreach (ProbeSetting setting in settings)
        {
            var request = new RetrievalRequest
            {
                QueryText = queryText,
                Applicability = applicability,
                Mode = setting.Mode,
                SemanticRanking = setting.SemanticRanking,
                Top = topValue
            };

            request.Validate();
            requests.Add(request);
        }

        return new ProbeCommand(name, settings, requests);
    }
}

/// <summary>
/// A named retrieval setting, such as <c>hybrid-semantic</c>, so a run can be repeated exactly.
/// </summary>
internal sealed record ProbeSetting(string Name, RetrievalMode Mode, bool SemanticRanking)
{
    private const string SemanticSuffix = "-semantic";

    /// <exception cref="ArgumentException">The setting name is not known.</exception>
    public static ProbeSetting Parse(string value)
    {
        string name = value.Trim().ToLowerInvariant();
        bool semanticRanking = name.EndsWith(SemanticSuffix, StringComparison.Ordinal);
        string modeName = semanticRanking ? name[..^SemanticSuffix.Length] : name;

        // A semantic suffix on any mode is parsed, so the request contract is what rejects it.
        RetrievalMode mode = modeName switch
        {
            "vector" => RetrievalMode.Vector,
            "keyword" => RetrievalMode.Keyword,
            "hybrid" => RetrievalMode.Hybrid,
            _ => throw new ArgumentException($"Unknown mode '{value}'. Use vector, keyword, hybrid, or hybrid-semantic.")
        };

        return new ProbeSetting(name, mode, semanticRanking);
    }
}