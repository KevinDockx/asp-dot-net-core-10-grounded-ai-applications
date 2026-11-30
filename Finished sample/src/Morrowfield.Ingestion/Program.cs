using System.ClientModel.Primitives;
using System.Globalization;
using Azure.Core;
using Azure.Identity;
using Azure.Search.Documents.Indexes;
using CommunityToolkit.VectorData.AzureAISearch;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;
using Morrowfield.Ingestion.Configuration;
using Morrowfield.Ingestion.Indexing;
using Morrowfield.Ingestion.Pipeline;
using Morrowfield.Ingestion.Verification;
using Morrowfield.Knowledge;
using OpenAI;

// Run this tool from the solution folder. Reading the copy in the output folder keeps the
// settings available even when the working directory is not the project folder.
var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true);

// A chunking profile is a prepared settings file layered over appsettings.json. The split-sections
// profile runs this same pipeline with a small chunk limit into its own index, inspection folder, and
// checkpoint, so evaluation can compare chunking without touching the production index or its checkpoint.
const string SplitSectionsProfile = "split-sections";
int profileIndex = Array.FindIndex(args, a => string.Equals(a, "--profile", StringComparison.OrdinalIgnoreCase));
string? profile = profileIndex >= 0 && profileIndex + 1 < args.Length ? args[profileIndex + 1] : null;

if (profileIndex >= 0 && !string.Equals(profile, SplitSectionsProfile, StringComparison.Ordinal))
{
    Console.Error.WriteLine($"--profile needs a prepared chunking profile. The one prepared profile is {SplitSectionsProfile}.");
    return 1;
}

if (profile is not null)
{
    builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, $"appsettings.{profile}.json"), optional: false);
}

builder.Services.AddOptions<IngestionOptions>()
    .Bind(builder.Configuration.GetSection(IngestionOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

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

// Embeddings go through the Microsoft.Extensions.AI abstraction. What sits behind it is the official
// OpenAI SDK, pointed at the Foundry resource's Azure OpenAI v1 endpoint.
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

    // The Foundry deployment name goes where the OpenAI SDK expects a model name, and the dimensions
    // are the ones the index field was built for.
    return openAIClient
        .GetEmbeddingClient(foundry.EmbeddingDeploymentName)
        .AsIEmbeddingGenerator(foundry.EmbeddingDimensions);
});

// The vector-data abstractions are Microsoft's; the Azure AI Search provider behind them is the
// .NET Foundation AI Community Toolkit package. The collection owns the one SearchIndexClient.
builder.Services.AddSingleton<VectorStoreCollection<string, KnowledgeRecord>>(serviceProvider =>
{
    var search = serviceProvider.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;
    var credential = serviceProvider.GetRequiredService<TokenCredential>();

    return new AzureAISearchCollection<string, KnowledgeRecord>(
        new SearchIndexClient(new Uri(search.Endpoint), credential),
        search.IndexName);
});

using var host = builder.Build();
var options = host.Services.GetRequiredService<IOptions<IngestionOptions>>().Value;

// Ctrl+C cancels the run instead of killing the process, and the token reaches every stage.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    Console.WriteLine();
    Console.WriteLine("Cancellation requested. Stopping after the current document.");
    cancellation.Cancel();
};

Console.WriteLine("Morrowfield ingestion");
Console.WriteLine();

if (profile is not null)
{
    Console.WriteLine($"  Profile      : {profile}, {options.MaxTokensPerChunk} tokens per chunk");
    Console.WriteLine();
}

if (args.Contains("--verify", StringComparer.OrdinalIgnoreCase))
{
    return RunVerification(options);
}

if (args.Contains("--schema", StringComparer.OrdinalIgnoreCase))
{
    return ReportSchema();
}

if (args.Contains("--create-index", StringComparer.OrdinalIgnoreCase))
{
    return await CreateIndexAsync(cancellation.Token);
}

if (args.Contains("--embed", StringComparer.OrdinalIgnoreCase))
{
    return await RunEmbeddingAsync(options, args, cancellation.Token);
}

if (args.Contains("--index", StringComparer.OrdinalIgnoreCase))
{
    return await RunIndexingAsync(options, args, cancellation.Token);
}

return await RunIngestionAsync(options, args, cancellation.Token);

async Task<int> RunIngestionAsync(IngestionOptions ingestionOptions, string[] commandLine, CancellationToken cancellationToken)
{
    List<FileInfo>? sources = DiscoverSources(ingestionOptions, commandLine);
    if (sources is null)
    {
        return 1;
    }

    IngestionRun.IngestionRunReport report;
    try
    {
        report = await IngestionRun.ExecuteAsync(ingestionOptions, sources, cancellationToken);
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("Ingestion was cancelled. No inspection output was written.");
        return 2;
    }

    Console.WriteLine($"  Succeeded    : {report.SucceededCount}");
    Console.WriteLine($"  Failed       : {report.FailedCount}");
    Console.WriteLine($"  Records      : {report.RecordCount}");
    Console.WriteLine();

    foreach (IngestionRun.DocumentOutcome document in report.Documents)
    {
        Console.WriteLine(document.Succeeded
            ? $"  OK      {document.SourceName} -> {document.DocumentId}, {document.RecordCount} records"
            : $"  FAILED  {document.FailureReason}");
    }

    Console.WriteLine();
    Console.WriteLine($"Inspection output written to {report.OutputFilePath}");

    return report.FailedCount == 0 ? 0 : 1;
}

/// <summary>
/// Lists the corpus and prints the discovery block both runs start with.
/// </summary>
List<FileInfo>? DiscoverSources(IngestionOptions ingestionOptions, string[] commandLine)
{
    var corpus = new DirectoryInfo(ingestionOptions.CorpusPath);
    if (!corpus.Exists)
    {
        Console.Error.WriteLine($"Corpus folder '{corpus.FullName}' was not found.");
        return null;
    }

    List<FileInfo> sources = [.. corpus.GetFiles("*.md").OrderBy(f => f.Name, StringComparer.Ordinal)];

    // --include lets the validation clip add the prepared invalid source without changing the corpus.
    int includeIndex = Array.FindIndex(commandLine, a => string.Equals(a, "--include", StringComparison.OrdinalIgnoreCase));
    if (includeIndex >= 0 && includeIndex + 1 < commandLine.Length)
    {
        sources.Add(new FileInfo(commandLine[includeIndex + 1]));
    }

    Console.WriteLine($"  Corpus       : {corpus.FullName}");
    Console.WriteLine($"  Discovered   : {sources.Count} Markdown sources");
    foreach (FileInfo source in sources)
    {
        Console.WriteLine($"                 - {source.Name}");
    }
    Console.WriteLine();

    return sources;
}

/// <summary>
/// Prints the index behavior of every field, read from the record contract. No service is contacted.
/// </summary>
int ReportSchema()
{
    var search = host.Services.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;

    Console.WriteLine($"  Index        : {search.IndexName}");
    Console.WriteLine($"  Record       : {typeof(KnowledgeRecord).FullName}");
    Console.WriteLine();

    foreach (KnowledgeIndexSchema.FieldDescription field in KnowledgeIndexSchema.Describe())
    {
        Console.WriteLine($"  {field.Name,-16} {field.Type,-22} {field.Behavior}");
    }

    Console.WriteLine();
    Console.WriteLine($"  Semantic configuration '{search.SemanticConfigurationName}' ranks on Title, Section, and Content.");

    return 0;
}

async Task<int> CreateIndexAsync(CancellationToken cancellationToken)
{
    var search = host.Services.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;
    if (!IsConfigured(search, foundry: null))
    {
        return 1;
    }

    ReportSchema();
    Console.WriteLine();

    var collection = host.Services.GetRequiredService<VectorStoreCollection<string, KnowledgeRecord>>();

    KnowledgeIndexSchema.SchemaOutcome outcome;
    try
    {
        outcome = await KnowledgeIndexSchema.EnsureAsync(collection, search.SemanticConfigurationName, cancellationToken);
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("Index creation was cancelled.");
        return 2;
    }

    Console.WriteLine(outcome.IndexExisted
        ? $"  Index '{outcome.IndexName}' already existed, so its fields were left unchanged."
        : $"  Index '{outcome.IndexName}' was created from the record contract.");

    Console.WriteLine(outcome.SemanticConfigurationExisted
        ? $"  Semantic configuration '{outcome.SemanticConfigurationName}' was already on the index."
        : $"  Semantic configuration '{outcome.SemanticConfigurationName}' was added with the Azure AI Search SDK.");

    return 0;
}

async Task<int> RunIndexingAsync(IngestionOptions ingestionOptions, string[] commandLine, CancellationToken cancellationToken)
{
    var search = host.Services.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;
    var foundry = host.Services.GetRequiredService<IOptions<FoundryOptions>>().Value;
    if (!IsConfigured(search, foundry))
    {
        return 1;
    }

    List<FileInfo>? sources = DiscoverSources(ingestionOptions, commandLine);
    if (sources is null)
    {
        return 1;
    }

    var collection = host.Services.GetRequiredService<VectorStoreCollection<string, KnowledgeRecord>>();
    var generator = host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();

    // The embedder refuses to start when the configured dimensions do not match the index field.
    ChunkEmbedder embedder;
    try
    {
        embedder = new ChunkEmbedder(generator, foundry);
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    if (!await collection.CollectionExistsAsync(cancellationToken))
    {
        Console.Error.WriteLine($"Index '{search.IndexName}' was not found. Create it first with --create-index.");
        return 1;
    }

    IngestionCheckpoint checkpoint = IngestionCheckpoint.Load(ingestionOptions.StatePath, search.IndexName);
    var sink = new AzureAISearchSinkWriter(collection, embedder, checkpoint, search);

    Console.WriteLine($"  Index        : {search.IndexName}");
    Console.WriteLine($"  Endpoint     : {search.Endpoint}");
    Console.WriteLine($"  Deployment   : {foundry.EmbeddingDeploymentName}, {foundry.EmbeddingDimensions} dimensions");
    Console.WriteLine($"  Checkpoint   : {(checkpoint.WasLoaded ? "loaded from the last run" : "none, every document is new")}");
    Console.WriteLine();

    IReadOnlyList<IngestionRun.DocumentOutcome> documents;
    try
    {
        documents = await IngestionRun.ExecuteAsync(ingestionOptions, sources, sink, cancellationToken);
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("Indexing was cancelled. The checkpoint was not updated, so the run can be repeated.");
        return 2;
    }

    Dictionary<string, AzureAISearchSinkWriter.DocumentIndexOutcome> indexed =
        sink.Documents.ToDictionary(d => d.DocumentId, StringComparer.Ordinal);

    int skipped = sink.Documents.Count(d => d.WasSkipped);
    int failed = documents.Count(d => !d.Succeeded);

    Console.WriteLine($"  Processed    : {sink.Documents.Count - skipped}");
    Console.WriteLine($"  Skipped      : {skipped}");
    Console.WriteLine($"  Failed       : {failed}");
    Console.WriteLine($"  Written      : {sink.RecordCount}");
    Console.WriteLine($"  Removed      : {sink.StaleRemovedCount}");
    Console.WriteLine();

    foreach (IngestionRun.DocumentOutcome document in documents)
    {
        if (!document.Succeeded)
        {
            Console.WriteLine($"  FAILED  {document.SourceName}: {document.FailureReason}");
            continue;
        }

        if (!indexed.TryGetValue(document.DocumentId!, out AzureAISearchSinkWriter.DocumentIndexOutcome? outcome))
        {
            // A source that produced no chunks never reaches the sink, so there is nothing to index.
            Console.WriteLine($"  EMPTY   {document.SourceName} -> {document.DocumentId}, no chunks to index");
            continue;
        }

        Console.WriteLine(outcome.WasSkipped
            ? $"  SKIP    {document.SourceName} -> {outcome.DocumentId}, unchanged content hash, nothing embedded or written"
            : $"  WRITE   {document.SourceName} -> {outcome.DocumentId}, {outcome.WrittenCount} written, {outcome.StaleRemovedCount} stale removed, {Plural(outcome.EmbeddingRequests, "embedding request")}");
    }

    Console.WriteLine();
    Console.WriteLine(sink.Embedder.RequestCount == 0
        ? "  Embedding    : no requests, nothing was embedded"
        : $"  Embedding    : {Plural(sink.Embedder.RequestCount, "request")}, {Plural(sink.Embedder.InputCount, "chunk")}, {sink.Embedder.Dimensions} dimensions, {sink.Embedder.Latency.TotalMilliseconds:F0} ms");
    Console.WriteLine();
    Console.WriteLine($"Checkpoint written to {checkpoint.FilePath}");

    return failed == 0 ? 0 : 1;
}

/// <summary>
/// Embeds every chunk and shows the result, without writing anything to Azure AI Search.
/// </summary>
async Task<int> RunEmbeddingAsync(IngestionOptions ingestionOptions, string[] commandLine, CancellationToken cancellationToken)
{
    var search = host.Services.GetRequiredService<IOptions<AzureAISearchOptions>>().Value;
    var foundry = host.Services.GetRequiredService<IOptions<FoundryOptions>>().Value;
    if (!IsConfigured(search, foundry))
    {
        return 1;
    }

    List<FileInfo>? sources = DiscoverSources(ingestionOptions, commandLine);
    if (sources is null)
    {
        return 1;
    }

    var generator = host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
    var embedder = new ChunkEmbedder(generator, foundry);

    // The same pipeline as an inspection run, so these are the records the inspection file holds.
    var sink = new InspectionSinkWriter(ingestionOptions.OutputPath);
    await IngestionRun.ExecuteAsync(ingestionOptions, sources, sink, cancellationToken);

    // One call per document, the way the Azure AI Search writer embeds them.
    foreach (var document in sink.Records.GroupBy(record => record.DocumentId))
    {
        await embedder.EmbedAsync([.. document], cancellationToken);
    }

    Console.WriteLine($"  Embedding    : {Plural(embedder.RequestCount, "request")}, {Plural(embedder.InputCount, "chunk")}, {embedder.Dimensions} dimensions, {embedder.Latency.TotalMilliseconds:F0} ms");
    Console.WriteLine();

    // Demo only: diagnostics never print vectors, but the start of one makes the numbers concrete.
    KnowledgeRecord sample = sink.Records[0];
    string firstValues = string.Join(", ", sample.ContentVector.ToArray().Take(5).Select(value => value.ToString("F4", CultureInfo.InvariantCulture)));
    Console.WriteLine($"  {sample.DocumentId}, {sample.Section}");
    Console.WriteLine($"  [{firstValues}, ...] {sample.ContentVector.Length} numbers");

    return 0;
}

static string Plural(int count, string noun) => count == 1 ? $"{count} {noun}" : $"{count} {noun}s";

/// <summary>
/// Reports the settings that still hold their shipped placeholder, instead of failing later with an
/// unexplained connection error.
/// </summary>
bool IsConfigured(AzureAISearchOptions search, FoundryOptions? foundry)
{
    List<string> missing = [];

    if (ConfigurationPlaceholders.IsPlaceholder(search.Endpoint))
    {
        missing.Add($"{AzureAISearchOptions.SectionName}:{nameof(AzureAISearchOptions.Endpoint)}");
    }

    if (foundry is not null)
    {
        if (ConfigurationPlaceholders.IsPlaceholder(foundry.InferenceEndpoint))
        {
            missing.Add($"{FoundryOptions.SectionName}:{nameof(FoundryOptions.InferenceEndpoint)}");
        }

        if (ConfigurationPlaceholders.IsPlaceholder(foundry.EmbeddingDeploymentName))
        {
            missing.Add($"{FoundryOptions.SectionName}:{nameof(FoundryOptions.EmbeddingDeploymentName)}");
        }
    }

    if (missing.Count == 0)
    {
        return true;
    }

    Console.Error.WriteLine($"Not configured yet: {string.Join(", ", missing)} {(missing.Count == 1 ? "still holds a placeholder value" : "still hold placeholder values")}.");
    Console.Error.WriteLine("Set them in src\\Morrowfield.Ingestion\\appsettings.json, then sign in with 'az login'.");

    return false;
}

int RunVerification(IngestionOptions ingestionOptions)
{
    IReadOnlyList<InspectionOutputVerifier.CheckResult> checks = InspectionOutputVerifier.Verify(ingestionOptions);

    foreach (InspectionOutputVerifier.CheckResult check in checks)
    {
        Console.WriteLine($"  {(check.Passed ? "PASS" : "FAIL")}  {check.Name,-24} {check.Detail}");
    }

    int failed = checks.Count(c => !c.Passed);
    Console.WriteLine();
    Console.WriteLine(failed == 0
        ? $"All {checks.Count} ingestion checks passed."
        : $"{failed} of {checks.Count} ingestion checks failed.");

    return failed == 0 ? 0 : 1;
}