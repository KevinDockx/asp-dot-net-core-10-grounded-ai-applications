using Morrowfield.Evaluation.Judgments;
using Morrowfield.Retrieval;

namespace Morrowfield.Evaluation.Scoring;

/// <summary>
/// Runs the labeled cases through named configurations. Every index a run reads is validated against
/// the judgments first, and nothing is scored until every label resolves.
/// </summary>
/// <remarks>
/// The run ends at ranked records. There is no chat client here, so generated answers are never part of it.
/// </remarks>
internal static class EvaluationRunner
{
    public static async Task<int> RunAsync(EvaluationCommand command, PreparedIndexes indexes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(indexes);

        // validate checks every prepared index; evaluate checks the ones its configurations read.
        List<ChunkingProfile> profiles = [.. command.Configurations.Select(configuration => configuration.Chunking).Distinct()];
        if (command.Name == EvaluationCommand.Validate)
        {
            profiles = [.. Enum.GetValues<ChunkingProfile>()];
        }

        List<IndexValidation> validations = [];
        foreach (ChunkingProfile profile in profiles)
        {
            PreparedIndex index = indexes.Open(profile);
            if (!await index.Collection.CollectionExistsAsync(cancellationToken))
            {
                EvaluationReport.WriteMissingIndex(index);
                return 1;
            }

            validations.Add(await SnapshotValidator.ValidateAsync(command.Judgments, index, cancellationToken));
        }

        if (command.Name == EvaluationCommand.Validate)
        {
            EvaluationReport.WriteValidation(validations, command.Judgments);
            return validations.All(validation => validation.Passed) ? 0 : 1;
        }

        EvaluationReport.WriteValidationSummary(validations);
        if (!validations.All(validation => validation.Passed))
        {
            return 1;
        }

        List<ConfigurationRun> runs = [];
        foreach (RetrievalConfiguration configuration in command.Configurations)
        {
            PreparedIndex index = indexes.Open(configuration.Chunking);

            // Every case runs live, one after the other, with the same labels and the same cutoff.
            List<CaseResult> cases = [];
            foreach (JudgedCase judged in command.Judgments.Cases)
            {
                RetrievalResult retrieval = await index.Retriever.RetrieveAsync(configuration.CreateRequest(judged), cancellationToken);
                cases.Add(new CaseResult(RetrievalMetrics.Score(judged, retrieval.Records), retrieval));
            }

            runs.Add(new ConfigurationRun(configuration, index.Name, cases));
        }

        if (runs.Count == 1)
        {
            EvaluationReport.WriteRun(runs[0], command.Judgments);
        }
        else
        {
            EvaluationReport.WriteComparison(runs, command.Judgments);
        }

        return 0;
    }
}

/// <param name="Score">The case's metrics.</param>
/// <param name="Retrieval">The retrieval result, kept for its latencies. Its content is never printed.</param>
internal sealed record CaseResult(CaseScore Score, RetrievalResult Retrieval);

/// <param name="Configuration">The named configuration.</param>
/// <param name="IndexName">The index it read.</param>
/// <param name="Cases">One result per judged case, in the judgments' order.</param>
internal sealed record ConfigurationRun(RetrievalConfiguration Configuration, string IndexName, IReadOnlyList<CaseResult> Cases)
{
    public MetricSummary Summary => RetrievalMetrics.Summarize([.. Cases.Select(result => result.Score)]);

    public TimeSpan TotalLatency => Cases.Aggregate(TimeSpan.Zero, (total, result) => total + result.Retrieval.TotalLatency);
}
