using System.Linq.Expressions;
using Azure.Search.Documents;
using Morrowfield.Knowledge;

namespace Morrowfield.Retrieval;

/// <summary>
/// The groups the signed-in user belongs to, used to trim retrieval to the content that user is
/// allowed to see.
/// </summary>
/// <remarks>
/// <para>
/// These values come from the caller's trusted group claims, never from the query text. A question
/// that mentions QC-1042 does not make Quality content visible to a Production user.
/// </para>
/// <para>
/// Azure role assignments decide whether the application may query the index at all. They don't say
/// which documents a particular end user may see, so that decision is made here, per request.
/// </para>
/// </remarks>
public sealed record GroupFilter
{
    /// <summary>The groups this solution knows. Anything else is rejected.</summary>
    public static IReadOnlyList<string> KnownGroups { get; } = ["Production", "Quality"];

    private GroupFilter(IReadOnlyList<string> groupIds)
    {
        GroupIds = groupIds;
    }

    public IReadOnlyList<string> GroupIds { get; }

    /// <summary>
    /// Creates a filter for one or more known groups.
    /// </summary>
    /// <exception cref="ArgumentException">No group is given, or a group is not on the allow-list.</exception>
    public static GroupFilter ForGroups(IEnumerable<string> groupIds)
    {
        ArgumentNullException.ThrowIfNull(groupIds);

        List<string> knownGroupIds = [];
        foreach (string groupId in groupIds)
        {
            string? knownGroup = KnownGroups.FirstOrDefault(g => string.Equals(g, groupId, StringComparison.OrdinalIgnoreCase));
            if (knownGroup is null)
            {
                throw new ArgumentException(
                    $"Unknown group '{groupId}'. Known groups are {string.Join(" and ", KnownGroups)}.", nameof(groupIds));
            }

            if (!knownGroupIds.Contains(knownGroup))
            {
                knownGroupIds.Add(knownGroup);
            }
        }

        return knownGroupIds.Count == 0
            ? throw new ArgumentException("At least one group is required.", nameof(groupIds))
            : new GroupFilter(knownGroupIds);
    }

    /// <summary>
    /// The filter as a typed expression for the vector-store abstractions: the record allows at least
    /// one of the caller's groups.
    /// </summary>
    /// <remarks>
    /// Built as one <c>AllowedGroupIds.Contains</c> test per group, joined with OR, because that is
    /// the collection test the Azure AI Search provider translates.
    /// </remarks>
    public Expression<Func<KnowledgeRecord, bool>> ToExpression()
    {
        Expression<Func<KnowledgeRecord, bool>>? expression = null;

        foreach (string groupId in GroupIds)
        {
            Expression<Func<KnowledgeRecord, bool>> allowsGroup = record => record.AllowedGroupIds.Contains(groupId);
            expression = expression is null ? allowsGroup : FilterExpressions.Or(expression, allowsGroup);
        }

        return expression!;
    }

    /// <summary>
    /// The same filter as an OData expression for the Azure AI Search SDK. Known group names never
    /// contain the comma delimiter, and <see cref="SearchFilter.Create(FormattableString)"/> quotes
    /// and escapes the value.
    /// </summary>
    public string ToODataFilter() =>
        SearchFilter.Create($"AllowedGroupIds/any(g: search.in(g, {string.Join(",", GroupIds)}, ','))");
}
