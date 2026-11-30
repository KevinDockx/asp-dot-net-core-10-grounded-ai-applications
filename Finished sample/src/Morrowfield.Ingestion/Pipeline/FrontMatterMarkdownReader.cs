using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DataIngestion;

namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// Reads a Morrowfield Markdown source: it validates and removes the metadata header, then hands the
/// remaining Markdown body to <see cref="MarkdownReader"/>.
/// </summary>
/// <remarks>
/// <para>
/// Removing the header is not only about metadata. <see cref="MarkdownReader"/> configures Markdig with
/// advanced extensions but not the YAML front matter extension, and it is sealed with a parameterless
/// constructor, so that cannot be changed. A leading '---' block is therefore read as ordinary Markdown:
/// the closing '---' turns the metadata lines into a setext heading, and that heading can end up in the
/// chunk breadcrumb and in chunk text. Splitting the header off first removes the problem at the source.
/// </para>
/// <para>
/// The parsed header is kept per document identifier, because <see cref="IngestionDocument"/> has no
/// metadata of its own. <see cref="KnowledgeChunkEnricher"/> reads it back when it enriches chunks.
/// </para>
/// </remarks>
internal sealed class FrontMatterMarkdownReader : IngestionDocumentReader
{
    private readonly MarkdownReader _markdown = new();
    private readonly ConcurrentDictionary<string, SourceMetadata> _metadata = new(StringComparer.Ordinal);

    public override async Task<IngestionDocument> ReadAsync(
        Stream source,
        string identifier,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);

        using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string text = await reader.ReadToEndAsync(cancellationToken);

        // Line endings are normalized before anything is hashed, so a record's identity does not
        // depend on how the file happens to be checked out.
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);

        string sourceName = Path.GetFileName(identifier);
        (DocumentFrontMatter frontMatter, string body) = DocumentFrontMatter.Split(text, sourceName);

        _metadata[identifier] = new SourceMetadata(frontMatter, ComputeHash(text));

        using var bodyStream = new MemoryStream(Encoding.UTF8.GetBytes(body));
        return await _markdown.ReadAsync(bodyStream, identifier, mediaType, cancellationToken);
    }

    /// <summary>
    /// Returns the validated metadata of a document the reader has already accepted.
    /// </summary>
    public SourceMetadata GetMetadata(string identifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);

        return _metadata.TryGetValue(identifier, out SourceMetadata? metadata)
            ? metadata
            : throw new InvalidOperationException($"No validated metadata was recorded for '{Path.GetFileName(identifier)}'.");
    }

    private static string ComputeHash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <param name="FrontMatter">The validated metadata header.</param>
    /// <param name="ContentHash">
    /// A hash of the complete normalized source file. Module 3 compares it to decide whether a
    /// document changed since the last run.
    /// </param>
    internal sealed record SourceMetadata(DocumentFrontMatter FrontMatter, string ContentHash);
}