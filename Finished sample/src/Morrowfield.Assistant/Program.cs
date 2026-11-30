using System.ClientModel.Primitives;
using Azure.Core;
using Azure.Identity;
using Azure.Search.Documents.Indexes;
using CommunityToolkit.VectorData.AzureAISearch;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;
using Morrowfield.Assistant.Authentication;
using Morrowfield.Assistant.Configuration;
using Morrowfield.Assistant.Grounding;
using Morrowfield.Knowledge;
using Morrowfield.Retrieval;
using OpenAI;

var builder = WebApplication.CreateBuilder(args);

// The development sign-in hands out two fictional users. Anywhere else, a real identity provider has
// to supply the plant and group claims, so the application refuses to start rather than fall back.
if (!builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "The development sign-in only runs in the Development environment. Configure a real authentication scheme that supplies trusted plant and group claims before running anywhere else.");
}

builder.Services.AddAuthentication(DevelopmentAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, DevelopmentAuthenticationHandler>(DevelopmentAuthenticationHandler.SchemeName, configureOptions: null);
builder.Services.AddAuthorization();

builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/");
    options.Conventions.AllowAnonymousToPage("/SignIn");
    options.Conventions.AllowAnonymousToPage("/Error");
    options.Conventions.AllowAnonymousToPage("/Privacy");
});

// Non-secret configuration, bound to strongly typed options and validated when the application starts.
builder.Services.AddOptions<FoundryOptions>()
    .Bind(builder.Configuration.GetSection(FoundryOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<AzureAISearchOptions>()
    .Bind(builder.Configuration.GetSection(AzureAISearchOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<GroundingOptions>()
    .Bind(builder.Configuration.GetSection(GroundingOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// One passwordless credential for every Azure service this application uses.
builder.Services.AddSingleton<TokenCredential>(_ => new DefaultAzureCredential());

// One OpenAI client for the Foundry resource. The chat and embedding deployments both come from it.
builder.Services.AddSingleton(serviceProvider =>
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

    return openAIClient;
});

builder.Services.AddChatClient(serviceProvider =>
{
    var foundry = serviceProvider.GetRequiredService<IOptions<FoundryOptions>>().Value;

    // The Foundry deployment name goes where the OpenAI SDK expects a model name.
    return serviceProvider.GetRequiredService<OpenAIClient>()
        .GetChatClient(foundry.ChatDeploymentName)
        .AsIChatClient();
});

// The question is embedded with the same deployment and dimensions ingestion used for the content.
builder.Services.AddEmbeddingGenerator(serviceProvider =>
{
    var foundry = serviceProvider.GetRequiredService<IOptions<FoundryOptions>>().Value;

    return serviceProvider.GetRequiredService<OpenAIClient>()
        .GetEmbeddingClient(foundry.EmbeddingDeploymentName)
        .AsIEmbeddingGenerator(foundry.EmbeddingDimensions);
});

// The vector-data abstractions are Microsoft's; the Azure AI Search provider behind them is the
// .NET Foundation AI Community Toolkit package. The collection owns the one connection to the service.
builder.Services.AddSingleton<VectorStoreCollection<string, KnowledgeRecord>>(serviceProvider =>
{
    var search = serviceProvider.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;
    var credential = serviceProvider.GetRequiredService<TokenCredential>();

    return new AzureAISearchCollection<string, KnowledgeRecord>(
        new SearchIndexClient(new Uri(search.Endpoint), credential),
        search.IndexName);
});

// The same retrieval code the evaluation runner measures.
builder.Services.AddSingleton(serviceProvider => new KnowledgeRetriever(
    serviceProvider.GetRequiredService<VectorStoreCollection<string, KnowledgeRecord>>(),
    serviceProvider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>(),
    serviceProvider.GetRequiredService<IOptions<AzureAISearchOptions>>().Value.SemanticConfigurationName,
    serviceProvider.GetRequiredService<ILogger<KnowledgeRetriever>>()));

builder.Services.AddSingleton<GroundedAnswerService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();