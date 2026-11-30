namespace Morrowfield.Ingestion.Pipeline;

/// <summary>
/// The controlled metadata header of a Morrowfield source document. These are the only fields the
/// course uses, and every one of them is required before a document may be indexed.
/// </summary>
/// <remarks>
/// The header is the YAML front matter block at the top of each Markdown file. It is parsed here
/// rather than with a YAML library, because the format is a flat list of "Key: Value" lines and one
/// bracketed list. A hand-written parser keeps the validation rules, and the failure messages,
/// visible in the code that the rest of the pipeline depends on.
/// </remarks>
internal sealed record DocumentFrontMatter(
    string DocumentId,
    string Title,
    string PlantId,
    string DocumentStatus,
    IReadOnlyList<string> AllowedGroupIds,
    int Revision,
    string SourceUri)
{
    private const string Fence = "---";

    private static readonly string[] RequiredKeys =
    [
        nameof(DocumentId),
        nameof(Title),
        nameof(PlantId),
        nameof(DocumentStatus),
        nameof(AllowedGroupIds),
        nameof(Revision),
        nameof(SourceUri)
    ];

    /// <summary>
    /// Splits a source file into its metadata header and its Markdown body.
    /// </summary>
    /// <param name="text">The complete source text, with line endings already normalized to \n.</param>
    /// <param name="sourceName">The file name, used in failure messages.</param>
    /// <returns>The parsed header and the Markdown body that follows it.</returns>
    /// <exception cref="InvalidDataException">The header is missing, incomplete, or invalid.</exception>
    public static (DocumentFrontMatter FrontMatter, string Body) Split(string text, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);

        if (!text.StartsWith(Fence + "\n", StringComparison.Ordinal))
        {
            throw Invalid(sourceName, "the file does not start with a '---' metadata header");
        }

        int end = text.IndexOf("\n" + Fence, Fence.Length, StringComparison.Ordinal);
        if (end < 0)
        {
            throw Invalid(sourceName, "the '---' metadata header is not closed");
        }

        string header = text[(Fence.Length + 1)..end];
        string body = text[(end + Fence.Length + 1)..].TrimStart('\n');

        return (Parse(header, sourceName), body);
    }

    private static DocumentFrontMatter Parse(string header, string sourceName)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);

        foreach (string line in header.Split('\n'))
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            int separator = line.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0)
            {
                throw Invalid(sourceName, $"metadata line '{line.Trim()}' is not a 'Key: Value' pair");
            }

            string key = line[..separator].Trim();
            string value = line[(separator + 1)..].Trim();
            if (!values.TryAdd(key, value))
            {
                throw Invalid(sourceName, $"metadata field '{key}' appears more than once");
            }
        }

        foreach (string key in RequiredKeys)
        {
            if (!values.TryGetValue(key, out string? value) || value.Length == 0)
            {
                throw Invalid(sourceName, $"required metadata field '{key}' is missing or empty");
            }
        }

        if (!int.TryParse(values[nameof(Revision)], out int revision) || revision < 1)
        {
            throw Invalid(sourceName, $"metadata field 'Revision' must be a positive whole number but was '{values[nameof(Revision)]}'");
        }

        IReadOnlyList<string> groups = ParseList(values[nameof(AllowedGroupIds)], sourceName);

        return new DocumentFrontMatter(
            values[nameof(DocumentId)],
            values[nameof(Title)],
            values[nameof(PlantId)],
            values[nameof(DocumentStatus)],
            groups,
            revision,
            values[nameof(SourceUri)]);
    }

    private static IReadOnlyList<string> ParseList(string value, string sourceName)
    {
        if (!value.StartsWith('[') || !value.EndsWith(']'))
        {
            throw Invalid(sourceName, $"metadata field 'AllowedGroupIds' must be a bracketed list such as [Production, Quality] but was '{value}'");
        }

        string[] groups = value[1..^1]
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        if (groups.Length == 0)
        {
            throw Invalid(sourceName, "metadata field 'AllowedGroupIds' must name at least one group");
        }

        return groups;
    }

    /// <summary>
    /// Builds a validation failure that names the source and the single reason it was rejected.
    /// Only the file name and the offending field are reported, never the document content.
    /// </summary>
    private static InvalidDataException Invalid(string sourceName, string reason) =>
        new($"{sourceName}: {reason}.");
}