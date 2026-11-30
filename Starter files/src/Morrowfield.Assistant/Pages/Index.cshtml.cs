using System.ClientModel;
using Azure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Morrowfield.Assistant.Configuration;

namespace Morrowfield.Assistant.Pages;

public class IndexModel : PageModel
{
    private readonly IChatClient _chatClient;
    private readonly FoundryOptions _foundry;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(IChatClient chatClient, IOptions<FoundryOptions> foundry, ILogger<IndexModel> logger)
    {
        _chatClient = chatClient;
        _foundry = foundry.Value;
        _logger = logger;
    }

    [BindProperty]
    public string? Question { get; set; }

    public string? Answer { get; private set; }

    public string? Message { get; private set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Question))
        {
            Message = "Type a question first.";
            return Page();
        }

        if (ConfigurationPlaceholders.IsPlaceholder(_foundry.InferenceEndpoint)
            || ConfigurationPlaceholders.IsPlaceholder(_foundry.ChatDeploymentName))
        {
            Message = "The Foundry settings in appsettings.json still contain placeholder values. "
                + "Set the inference endpoint and the chat deployment name, then ask again.";
            return Page();
        }

        try
        {
            // The question goes straight to the model. Nothing is retrieved, so nothing can be cited.
            var response = await _chatClient.GetResponseAsync(Question, cancellationToken: cancellationToken);
            Answer = response.Text;
        }
        catch (AuthenticationFailedException exception)
        {
            _logger.LogError(exception, "Could not acquire a token for the Foundry chat deployment.");
            Message = "Could not sign in to Azure. Run az login for the right tenant and subscription, then ask again.";
        }
        catch (ClientResultException exception)
        {
            _logger.LogError(exception, "The Foundry chat deployment rejected the request.");
            Message = "The chat deployment rejected the request. Check the deployment name and your access, then ask again.";
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(exception, "Could not reach the Foundry inference endpoint.");
            Message = "Could not reach the inference endpoint. Check the endpoint value and your network, then ask again.";
        }

        return Page();
    }
}