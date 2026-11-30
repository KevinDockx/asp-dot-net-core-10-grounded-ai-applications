using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// The ingestion pipeline itself is built in module 2. This shell only shows the
// configuration the pipeline will run against.
var builder = Host.CreateApplicationBuilder(args);

// Run this tool from the solution folder. Reading the copy in the output folder keeps the
// settings available even when the working directory is not the project folder.
builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true);

using var host = builder.Build();

var configuration = host.Services.GetRequiredService<IConfiguration>();

Console.WriteLine("Morrowfield ingestion");
Console.WriteLine();
Console.WriteLine($"  Corpus path          : {configuration["Ingestion:CorpusPath"]}");
Console.WriteLine($"  Foundry endpoint     : {configuration["Foundry:InferenceEndpoint"]}");
Console.WriteLine($"  Embedding deployment : {configuration["Foundry:EmbeddingDeploymentName"]}");
Console.WriteLine($"  Search endpoint      : {configuration["AzureAISearch:Endpoint"]}");
Console.WriteLine($"  Index name           : {configuration["AzureAISearch:IndexName"]}");
Console.WriteLine();
Console.WriteLine("No ingestion pipeline is configured yet.");