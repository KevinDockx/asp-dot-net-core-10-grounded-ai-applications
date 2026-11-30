using System.Linq.Expressions;
using Azure.Search.Documents;
using Morrowfield.Knowledge;

namespace Morrowfield.Retrieval;

/// <summary>
/// The trusted values that decide which content applies to a request: the plant, and that the
/// content is the current controlled version.
/// </summary>
/// <remarks>
/// <para>
/// These values come from the caller's context, never from the query text. A question that mentions
/// Antwerp does not make Antwerp content applicable to a Rotterdam user.
/// </para>
/// <para>
/// Group authorization (<see cref="KnowledgeRecord.AllowedGroupIds"/>) is deliberately not part of
/// this filter. It depends on who is asking, so it is applied on the authenticated application path,
/// where trusted group claims exist.
/// </para>
/// </remarks>
public sealed record ApplicabilityFilter
{
    /// <summary>The document status of current controlled content.</summary>
    public const string CurrentStatus = "Current";

    /// <summary>The plants this solution has content for. Anything else is rejected.</summary>
    public static IReadOnlyList<string> KnownPlants { get; } = ["Rotterdam", "Antwerp"];

    private static readonly IReadOnlyList<string> s_fieldNames =
        [nameof(KnowledgeRecord.PlantId), nameof(KnowledgeRecord.DocumentStatus)];

    private ApplicabilityFilter(string plantId, string documentStatus)
    {
        PlantId = plantId;
        DocumentStatus = documentStatus;
    }

    public string PlantId { get; }

    public string DocumentStatus { get; }

    /// <summary>
    /// The index fields this filter constrains. Safe to log, because they name fields, not values.
    /// </summary>
    public IReadOnlyList<string> FieldNames => s_fieldNames;

    /// <summary>
    /// Creates a filter for current content at one known plant.
    /// </summary>
    /// <exception cref="ArgumentException">The plant is not on the allow-list.</exception>
    public static ApplicabilityFilter ForCurrent(string plantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plantId);

        string? knownPlant = KnownPlants.FirstOrDefault(p => string.Equals(p, plantId, StringComparison.OrdinalIgnoreCase));

        return knownPlant is null
            ? throw new ArgumentException(
                $"Unknown plant '{plantId}'. Known plants are {string.Join(" and ", KnownPlants)}.", nameof(plantId))
            : new ApplicabilityFilter(knownPlant, CurrentStatus);
    }

    /// <summary>
    /// The filter as a typed expression for the vector-store abstractions. The provider translates it
    /// into the service's filter syntax and quotes the captured values, so no filter text is built by hand.
    /// </summary>
    public Expression<Func<KnowledgeRecord, bool>> ToExpression()
    {
        string plantId = PlantId;
        string documentStatus = DocumentStatus;

        return record => record.PlantId == plantId && record.DocumentStatus == documentStatus;
    }

    /// <summary>
    /// The same filter as an OData expression for the Azure AI Search SDK. The field names are fixed,
    /// and <see cref="SearchFilter.Create(FormattableString)"/> quotes and escapes the values.
    /// </summary>
    public string ToODataFilter() =>
        SearchFilter.Create($"PlantId eq {PlantId} and DocumentStatus eq {DocumentStatus}");
}