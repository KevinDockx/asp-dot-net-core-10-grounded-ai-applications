using System.ClientModel;
using Azure;
using Azure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;
using Morrowfield.Assistant.Authentication;
using Morrowfield.Assistant.Configuration;
using Morrowfield.Assistant.Grounding;
using Morrowfield.Retrieval;

namespace Morrowfield.Assistant.Pages;

public class IndexModel : PageModel
{
    private readonly GroundedAnswerService _answers;
    private readonly FoundryOptions _foundry;
    private readonly AzureAISearchOptions _search;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(
        GroundedAnswerService answers,
        IOptions<FoundryOptions> foundry,
        IOptions<AzureAISearchOptions> search,
        IOptions<GroundingOptions> grounding,
        ILogger<IndexModel> logger)
    {
        _answers = answers;
        _foundry = foundry.Value;
        _search = search.Value;
        MinimumRerankerScore = grounding.Value.MinimumRerankerScore;
        _logger = logger;
    }

    [BindProperty]
    public string? Question { get; set; }

    public CallerContext? Caller { get; private set; }

    public GroundedAnswer? Result { get; private set; }

    public double MinimumRerankerScore { get; }

    public string? Message { get; private set; }

    public void OnGet()
    {
        CallerContext.TryCreate(User, out CallerContext? caller);
        Caller = caller;
    }

    public Task<IActionResult> OnPostAsync(CancellationToken cancellationToken) =>
        HandleAsync(generate: true, cancellationToken);

    public Task<IActionResult> OnPostEvidenceAsync(CancellationToken cancellationToken) =>
        HandleAsync(generate: false, cancellationToken);

    private async Task<IActionResult> HandleAsync(bool generate, CancellationToken cancellationToken)
    {
        // The caller context comes from the authenticated principal, never from the form.
        if (!CallerContext.TryCreate(User, out CallerContext? caller))
        {
            Message = "Your sign-in doesn't carry one plant and at least one group, so nothing can be retrieved.";
            return Page();
        }

        Caller = caller;

        if (string.IsNullOrWhiteSpace(Question))
        {
            Message = "Type a question first.";
            return Page();
        }

        if (Question.Length > RetrievalRequest.MaxQueryLength)
        {
            Message = $"The question is {Question.Length} characters. The limit is {RetrievalRequest.MaxQueryLength}.";
            return Page();
        }

        if (!IsConfigured(generate))
        {
            Message = "The Foundry or Azure AI Search settings in appsettings.json still contain placeholder values. "
                + "Set the endpoints and deployment names, then ask again.";
            return Page();
        }

        try
        {
            Result = await _answers.AnswerAsync(Question, caller, generate, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The browser went away, so the search and model calls were cancelled with it.
            _logger.LogInformation("Answer request cancelled (request-cancelled).");
            return new EmptyResult();
        }
        catch (AuthenticationFailedException exception)
        {
            _logger.LogError(exception, "Could not acquire a token for an Azure service.");
            Message = "Could not sign in to Azure. Run az login for the right tenant and subscription, then ask again.";
        }
        catch (ClientResultException exception)
        {
            // Only the status is logged. The service message can echo request details.
            _logger.LogError("A Foundry deployment rejected the request with status {Status}.", exception.Status);
            Message = "A model deployment rejected the request. Check the deployment names and your access, then ask again.";
        }
        catch (RequestFailedException exception)
        {
            LogSearchFailure(exception);
        }
        catch (VectorStoreException exception) when (exception.InnerException is RequestFailedException inner)
        {
            // The provider wraps Azure AI Search failures in the abstraction's own exception type.
            LogSearchFailure(inner);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(exception, "Could not reach an Azure endpoint.");
            Message = "Could not reach an Azure endpoint. Check the endpoint values and your network, then ask again.";
        }

        return Page();
    }

    private void LogSearchFailure(RequestFailedException exception)
    {
        _logger.LogError(
            "The Azure AI Search request failed with status {Status}, error code {ErrorCode}.",
            exception.Status,
            exception.ErrorCode ?? "none");
        Message = "The Azure AI Search request failed. Check the endpoint, the index name, and your access, then ask again.";
    }

    private bool IsConfigured(bool generate) =>
        !ConfigurationPlaceholders.IsPlaceholder(_foundry.InferenceEndpoint)
        && !ConfigurationPlaceholders.IsPlaceholder(_foundry.EmbeddingDeploymentName)
        && !ConfigurationPlaceholders.IsPlaceholder(_search.Endpoint)
        && (!generate || !ConfigurationPlaceholders.IsPlaceholder(_foundry.ChatDeploymentName));
}