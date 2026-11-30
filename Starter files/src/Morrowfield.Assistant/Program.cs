using System.ClientModel.Primitives;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Morrowfield.Assistant.Configuration;
using OpenAI;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorPages();

// Non-secret configuration, bound to strongly typed options and validated when the application starts.
builder.Services.AddOptions<FoundryOptions>()
    .Bind(builder.Configuration.GetSection(FoundryOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<AzureAISearchOptions>()
    .Bind(builder.Configuration.GetSection(AzureAISearchOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// One passwordless credential for every Azure service this application uses.
builder.Services.AddSingleton<TokenCredential>(_ => new DefaultAzureCredential());

builder.Services.AddChatClient(serviceProvider =>
{
    var foundry = serviceProvider.GetRequiredService<IOptions<FoundryOptions>>().Value;
    var credential = serviceProvider.GetRequiredService<TokenCredential>();

    var tokenPolicy = new BearerTokenPolicy(credential, "https://cognitiveservices.azure.com/.default");

    // OpenAI 2.14.0 still marks the token-authenticated constructor as evaluation only,
    // so OPENAI001 is suppressed for this one statement.
#pragma warning disable OPENAI001
    var openAIClient = new OpenAIClient(tokenPolicy, new OpenAIClientOptions
    {
        Endpoint = new Uri(foundry.InferenceEndpoint)
    });
#pragma warning restore OPENAI001

    // The Foundry deployment name goes where the OpenAI SDK expects a model name.
    return openAIClient.GetChatClient(foundry.ChatDeploymentName).AsIChatClient();
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();