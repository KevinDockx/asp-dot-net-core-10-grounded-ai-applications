using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DataIngestion;

namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// Puts the validated document metadata, the structural location, and a stable identity onto every chunk.
/// </summary>
/// <remarks>
/// A chunker produces text and a heading breadcrumb, nothing else: element metadata is not carried into
/// chunks. Everything the retrieval side filters, cites, and updates on therefore has to be attached here.
/// Authorization is not decided here; the pipeline only records the groups the source itself declares.
/// </remarks>
internal sealed partial class KnowledgeChunkEnricher(FrontMatterMarkdownReader reader) : IngestionChunkProcessor<string>
{
    private readonly FrontMatterMarkdownReader _reader = reader
        ?? throw new ArgumentNullException(nameof(reader));

    public override async IAsyncEnumerable<IngestionChunk<string>> ProcessAsync(
        IAsyncEnumerable<IngestionChunk<string>> chunks,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        await foreach (IngestionChunk<string> chunk in chunks.WithCancellation(cancellationToken))
        {
            FrontMatterMarkdownReader.SourceMetadata source = _reader.GetMetadata(chunk.Document.Identifier);
            DocumentFrontMatter frontMatter = source.FrontMatter;

            string section = SectionFrom(chunk.Context, frontMatter.Title);

            // The chunker joins elements with the platform newline. Normalizing it here keeps the
            // chunk text, and therefore the key derived from it, the same on every machine.
            string content = chunk.Content.Replace("\r\n", "\n", StringComparison.Ordinal);

            var enriched = new IngestionChunk<string>(content, chunk.Document, chunk.Context);

            enriched.Metadata[KnowledgeMetadata.DocumentId] = frontMatter.DocumentId;
            enriched.Metadata[KnowledgeMetadata.Title] = frontMatter.Title;
            enriched.Metadata[KnowledgeMetadata.Section] = section;
            enriched.Metadata[KnowledgeMetadata.PlantId] = frontMatter.PlantId;
            enriched.Metadata[KnowledgeMetadata.DocumentStatus] = frontMatter.DocumentStatus;
            enriched.Metadata[KnowledgeMetadata.AllowedGroupIds] = frontMatter.AllowedGroupIds.ToList();
            enriched.Metadata[KnowledgeMetadata.Revision] = frontMatter.Revision;
            enriched.Metadata[KnowledgeMetadata.SourceUri] = frontMatter.SourceUri;
            enriched.Metadata[KnowledgeMetadata.ContentHash] = source.ContentHash;
            enriched.Metadata[KnowledgeMetadata.ChunkId] = ChunkIdFor(frontMatter.DocumentId, section, content);

            yield return enriched;
        }
    }

    /// <summary>
    /// Derives the chunk key from the document, its section, and its text.
    /// </summary>
    /// <remarks>
    /// The key is a hash, not a counter and not a new GUID, so an unchanged document produces the same
    /// keys on every run. That is what lets module 3 rewrite a revision without orphaning records, and
    /// it is why the verification command can compare two runs at all.
    /// </remarks>
    private static string ChunkIdFor(string documentId, string section, string content)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{documentId}\n{section}\n{content}"));

        // Azure AI Search document keys allow letters, digits, dashes, underscores, and equals signs.
        return $"{documentId}-{Convert.ToHexStringLower(hash)[..16]}";
    }

    /// <summary>
    /// Turns the chunker's heading breadcrumb into the single <c>Section</c> value the record uses.
    /// </summary>
    /// <remarks>
    /// <see cref="IngestionChunk{T}.Context"/> is the heading trail with its Markdown markers left in,
    /// for example "# MX-400 Pressure Sensor Replacement ## Section 4: Confirm the new sensor settles".
    /// The deepest heading is the one that describes where the chunk sits.
    /// </remarks>
    private static string SectionFrom(string? context, string title)
    {
        if (string.IsNullOrWhiteSpace(context))
        {
            return title;
        }

        MatchCollection markers = HeadingMarker().Matches(context);
        if (markers.Count == 0)
        {
            return title;
        }

        Match last = markers[^1];
        string section = context[(last.Index + last.Length)..].Trim();

        return section.Length == 0 ? title : section;
    }

    [GeneratedRegex(@"(?:^|\s)#{1,6}\s+")]
    private static partial Regex HeadingMarker();
}