using System.ClientModel;
using System.ClientModel.Primitives;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Search.Documents.Indexes;
using CommunityToolkit.VectorData.AzureAISearch;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;
using Morrowfield.Evaluation.Configuration;
using Morrowfield.Evaluation.Diagnostics;
using Morrowfield.Evaluation.Probe;
using Morrowfield.Evaluation.Scoring;
using Morrowfield.Knowledge;
using Morrowfield.Retrieval;
using OpenAI;

// A developer retrieval probe and a labeled retrieval evaluation. Both send requests through the shared
// KnowledgeRetriever, the same retrieval code the application serves answers from, so what is inspected
// and measured here is what is served.

if (args.Length == 0)
{
    ProbeReport.WriteUsage(Console.Out);
    EvaluationReport.WriteUsage(Console.Out);
    return 0;
}

if (!ProbeCommand.IsKnown(args[0]) && !EvaluationCommand.IsKnown(args[0]))
{
    Console.Error.WriteLine($"Unknown command '{args[0]}'.");
    Console.Error.WriteLine();
    ProbeReport.WriteUsage(Console.Error);
    EvaluationReport.WriteUsage(Console.Error);
    return 1;
}

// Every request is validated here, before any service is called. Exactly one of the two commands is set.
ProbeCommand? probeCommand = null;
EvaluationCommand? evaluationCommand = null;
try
{
    if (EvaluationCommand.IsKnown(args[0]))
    {
        evaluationCommand = EvaluationCommand.Parse(args);
    }
    else
    {
        probeCommand = ProbeCommand.Parse(args);
    }
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine("Run the probe without arguments to see the usage.");
    return 1;
}
catch (InvalidDataException ex)
{
    // The judgments are checked offline, so a broken dataset is reported before configuration matters.
    Console.Error.WriteLine(ex.Message);
    return 1;
}

if (evaluationCommand is not null)
{
    EvaluationReport.WriteHeader(evaluationCommand);
}

// Settings come from the appsettings.json copied next to the probe, then from environment variables
// such as Foundry__InferenceEndpoint. The probe's arguments are commands, not configuration, so they
// are not passed to the host builder.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    ContentRootPath = AppContext.BaseDirectory
});

builder.Logging.ClearProviders();
builder.Logging.AddProvider(new SingleLineConsoleLoggerProvider());

builder.Services.AddOptions<FoundryOptions>()
    .Bind(builder.Configuration.GetSection(FoundryOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<AzureAISearchOptions>()
    .Bind(builder.Configuration.GetSection(AzureAISearchOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// One passwordless credential for every Azure service this tool uses.
builder.Services.AddSingleton<TokenCredential>(_ => new DefaultAzureCredential());

// The query is embedded with the same deployment and dimensions ingestion used for the content.
builder.Services.AddEmbeddingGenerator(serviceProvider =>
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

    return openAIClient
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

builder.Services.AddSingleton(serviceProvider => new KnowledgeRetriever(
    serviceProvider.GetRequiredService<VectorStoreCollection<string, KnowledgeRecord>>(),
    serviceProvider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>(),
    serviceProvider.GetRequiredService<IOptions<AzureAISearchOptions>>().Value.SemanticConfigurationName,
    serviceProvider.GetRequiredService<ILogger<KnowledgeRetriever>>()));

// Evaluation reads both prepared indexes, each through its own KnowledgeRetriever with the same
// embedding deployment, semantic configuration, and credential.
builder.Services.AddSingleton(serviceProvider =>
{
    var search = serviceProvider.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;
    var credential = serviceProvider.GetRequiredService<TokenCredential>();

    return new PreparedIndexes(
        new SearchIndexClient(new Uri(search.Endpoint), credential),
        serviceProvider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>(),
        search);
});

using var host = builder.Build();

var searchOptions = host.Services.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;
var foundryOptions = host.Services.GetRequiredService<IOptions<FoundryOptions>>().Value;
if (!IsConfigured(searchOptions, foundryOptions))
{
    return 1;
}

if (foundryOptions.EmbeddingDimensions != KnowledgeRecord.ContentVectorDimensions)
{
    Console.Error.WriteLine(
        $"Foundry:EmbeddingDimensions is {foundryOptions.EmbeddingDimensions}, but the index vector field is " +
        $"{KnowledgeRecord.ContentVectorDimensions}. Use the deployment and dimensions the index was built with.");
    return 1;
}

// Ctrl+C cancels the run instead of killing the process, and the token reaches every service call.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

// The evaluation header was already written, before configuration was checked.
if (evaluationCommand is null)
{
    Console.WriteLine("Morrowfield retrieval probe");
    Console.WriteLine();
}

var collection = host.Services.GetRequiredService<VectorStoreCollection<string, KnowledgeRecord>>();
var retriever = host.Services.GetRequiredService<KnowledgeRetriever>();

try
{
    if (evaluationCommand is not null)
    {
        return await EvaluationRunner.RunAsync(evaluationCommand, host.Services.GetRequiredService<PreparedIndexes>(), cancellation.Token);
    }

    // Not an evaluation command, so the probe command was parsed above.
    ProbeCommand command = probeCommand!;

    if (!await collection.CollectionExistsAsync(cancellation.Token))
    {
        Console.Error.WriteLine(
            $"Index '{searchOptions.IndexName}' was not found. Create and fill it with Morrowfield.Ingestion first, using --create-index and then --index.");
        return 1;
    }

    if (command.Name == ProbeCommand.Retrieve)
    {
        RetrievalResult result = await retriever.RetrieveAsync(command.Requests[0], cancellation.Token);
        ProbeReport.WriteRetrieval(result, searchOptions.SemanticConfigurationName);
        return 0;
    }

    // Every setting runs live with the same query, filter, and top, one after the other.
    ProbeReport.WriteComparisonHeader(command, searchOptions.SemanticConfigurationName);

    List<RetrievalResult> results = [];
    foreach (RetrievalRequest request in command.Requests)
    {
        results.Add(await retriever.RetrieveAsync(request, cancellation.Token));
    }

    ProbeReport.WriteComparison(command.Settings, results);
    return 0;
}
catch (OperationCanceledException)
{
    Console.WriteLine();
    Console.WriteLine("Retrieval was cancelled.");
    return 2;
}
catch (RequestFailedException ex)
{
    return ReportSearchFailure(ex);
}
catch (VectorStoreException ex) when (ex.InnerException is RequestFailedException inner)
{
    // The provider wraps Azure AI Search failures in the abstraction's own exception type.
    return ReportSearchFailure(inner);
}
catch (ClientResultException ex)
{
    Console.Error.WriteLine($"The embedding request failed with status {ex.Status}. Check the deployment name and the 'Cognitive Services OpenAI User' role.");
    return 1;
}

// Only the status and the error code are printed. A service message can echo request details.
static int ReportSearchFailure(RequestFailedException ex)
{
    Console.Error.WriteLine($"The Azure AI Search request failed with status {ex.Status}, error code {ex.ErrorCode ?? "none"}.");
    return 1;
}

/// <summary>
/// Reports the settings that still hold their shipped placeholder, instead of failing later with an
/// unexplained connection error.
/// </summary>
static bool IsConfigured(AzureAISearchOptions search, FoundryOptions foundry)
{
    List<string> missing = [];

    if (ConfigurationPlaceholders.IsPlaceholder(search.Endpoint))
    {
        missing.Add($"{AzureAISearchOptions.SectionName}:{nameof(AzureAISearchOptions.Endpoint)}");
    }

    if (ConfigurationPlaceholders.IsPlaceholder(foundry.InferenceEndpoint))
    {
        missing.Add($"{FoundryOptions.SectionName}:{nameof(FoundryOptions.InferenceEndpoint)}");
    }

    if (ConfigurationPlaceholders.IsPlaceholder(foundry.EmbeddingDeploymentName))
    {
        missing.Add($"{FoundryOptions.SectionName}:{nameof(FoundryOptions.EmbeddingDeploymentName)}");
    }

    if (missing.Count == 0)
    {
        return true;
    }

    Console.Error.WriteLine($"Not configured yet: {string.Join(", ", missing)} {(missing.Count == 1 ? "still holds a placeholder value" : "still hold placeholder values")}.");
    Console.Error.WriteLine("Set them in src\\Morrowfield.Evaluation\\appsettings.json, then sign in with 'az login'.");

    return false;
}