using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Morrowfield.Assistant.Authentication;
using Morrowfield.Assistant.Configuration;
using Morrowfield.Retrieval;

namespace Morrowfield.Assistant.Grounding;

/// <summary>
/// Runs one grounded request: retrieve with trusted filters, apply the evidence rule and bounds,
/// generate from the sources, and resolve citations from the records behind them.
/// </summary>
/// <remarks>
/// The one log line per request names the outcome, the reason code, the mode, the counts, and the
/// timings. It never contains claims, the question, the prompt, or retrieved or generated text.
/// </remarks>
public sealed class GroundedAnswerService
{
    private const string ModeName = "Hybrid + semantic";

    private readonly KnowledgeRetriever _retriever;
    private readonly IChatClient _chatClient;
    private readonly GroundingOptions _options;
    private readonly ILogger<GroundedAnswerService> _logger;

    public GroundedAnswerService(
        KnowledgeRetriever retriever,
        IChatClient chatClient,
        IOptions<GroundingOptions> options,
        ILogger<GroundedAnswerService> logger)
    {
        _retriever = retriever;
        _chatClient = chatClient;
        _options = options.Value;
        _logger = logger;
    }

    /// <param name="question">The validated question. It is searched for and answered, never used to filter.</param>
    /// <param name="caller">The trusted caller context from the authenticated principal.</param>
    /// <param name="generate">Whether to call the chat model, or stop after building the context.</param>
    /// <param name="cancellationToken">The request's aborted token, passed to every external call.</param>
    public async Task<GroundedAnswer> AnswerAsync(
        string question, CallerContext caller, bool generate, CancellationToken cancellationToken)
    {
        var request = new RetrievalRequest
        {
            QueryText = question,
            // Applicability comes from the caller's trusted plant claim. The question is only searched for.
            Applicability = ApplicabilityFilter.ForCurrent(caller.PlantId),
            // Group authorization comes from the group claims too, so the question can't widen it.
            Groups = GroupFilter.ForGroups(caller.GroupIds),
            Mode = RetrievalMode.Hybrid,
            SemanticRanking = true,
            Top = _options.MaxSources
        };

        RetrievalResult retrieval = await _retriever.RetrieveAsync(request, cancellationToken);

        EvidenceSet evidence = EvidenceSelector.Select(retrieval.Records, _options);

        if (evidence.Sources.Count == 0)
        {
            // Nothing this caller may see meets the evidence rule. The model could only answer from
            // memory, so generation is skipped and the limitation is returned instead.
            GroundedAnswer limitation = GroundedAnswer.InsufficientEvidence(retrieval, evidence);
            LogOutcome(limitation);
            return limitation;
        }

        IList<ChatMessage> messages = GroundingPrompt.Build(question, evidence);

        if (!generate)
        {
            GroundedAnswer evidenceOnly = GroundedAnswer.EvidenceOnly(retrieval, evidence, FormatPreview(messages));
            LogOutcome(evidenceOnly);
            return evidenceOnly;
        }

        long modelStartedAt = Stopwatch.GetTimestamp();
        ChatResponse response = await _chatClient.GetResponseAsync(messages, cancellationToken: cancellationToken);
        TimeSpan modelLatency = Stopwatch.GetElapsedTime(modelStartedAt);

        CitationResolution citations = CitationResolver.Resolve(response.Text, evidence);

        GroundedAnswer answer = GroundedAnswer.Answered(retrieval, evidence, response.Text, citations, modelLatency, response.Usage);
        LogOutcome(answer);
        return answer;
    }

    private static string FormatPreview(IList<ChatMessage> messages) =>
        string.Join(Environment.NewLine + Environment.NewLine, messages.Select(message => $"[{message.Role}]{Environment.NewLine}{message.Text}"));

    private void LogOutcome(GroundedAnswer answer)
    {
        string outcome = answer.Outcome switch
        {
            AnswerOutcome.EvidenceOnly => "evidence-only",
            AnswerOutcome.Answered => "answered",
            AnswerOutcome.InsufficientEvidence => "insufficient-evidence",
            _ => throw new UnreachableException($"Unknown outcome '{answer.Outcome}'.")
        };

        _logger.LogInformation(
            "Answer {RequestId}: {Outcome}, reason {ReasonCode}, {Mode}, {SourceCount} sources, {CitationCount} citations, {RejectedMarkerCount} rejected markers, retrieval {RetrievalMs} ms, model {ModelLatency}, tokens {InputTokens} in, {OutputTokens} out",
            answer.RequestId,
            outcome,
            answer.Evidence.ReasonCode ?? "none",
            ModeName,
            answer.Evidence.Sources.Count,
            answer.Citations.Count,
            answer.RejectedMarkerCount,
            $"{answer.Retrieval.TotalLatency.TotalMilliseconds:F0}",
            answer.ModelLatency is null ? "skipped" : $"{answer.ModelLatency.Value.TotalMilliseconds:F0} ms",
            answer.InputTokenCount?.ToString() ?? "n/a",
            answer.OutputTokenCount?.ToString() ?? "n/a");
    }
}
