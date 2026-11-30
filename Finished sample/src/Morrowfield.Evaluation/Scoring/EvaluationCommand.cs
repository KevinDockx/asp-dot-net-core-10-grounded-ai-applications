using Morrowfield.Evaluation.Judgments;

namespace Morrowfield.Evaluation.Scoring;

/// <summary>
/// A parsed evaluation command line, with the judgments it runs on. Both are checked before any
/// service is called.
/// </summary>
/// <param name="Name">The command, <c>validate</c> or <c>evaluate</c>.</param>
/// <param name="Configurations">The named configurations to score, in order. Empty for <c>validate</c>.</param>
/// <param name="Judgments">The labeled judgments, already checked for shape.</param>
internal sealed record EvaluationCommand(string Name, IReadOnlyList<RetrievalConfiguration> Configurations, JudgmentSet Judgments)
{
    public const string Validate = "validate";
    public const string Evaluate = "evaluate";

    public static bool IsKnown(string name) => name is Validate or Evaluate;

    /// <exception cref="ArgumentException">The command line is not valid.</exception>
    /// <exception cref="InvalidDataException">The judgments are missing or not valid.</exception>
    public static EvaluationCommand Parse(string[] args)
    {
        string name = args[0];
        string? configurationName = null;
        bool all = false;

        for (int i = 1; i < args.Length; i++)
        {
            string argument = args[i];
            switch (argument)
            {
                case "--config" when name == Evaluate:
                    configurationName = i + 1 < args.Length
                        ? args[++i]
                        : throw new ArgumentException("--config needs a configuration name, such as --config baseline.");
                    break;
                case "--all" when name == Evaluate:
                    all = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{argument}' for {name}.");
            }
        }

        if (all && configurationName is not null)
        {
            throw new ArgumentException("Use --config to score one configuration, or --all to compare them, not both.");
        }

        IReadOnlyList<RetrievalConfiguration> configurations = name switch
        {
            Validate => [],
            _ when all => RetrievalConfiguration.All,
            _ => [RetrievalConfiguration.Find(configurationName ?? RetrievalConfiguration.Baseline)]
        };

        return new EvaluationCommand(name, configurations, JudgmentSet.Load());
    }
}
