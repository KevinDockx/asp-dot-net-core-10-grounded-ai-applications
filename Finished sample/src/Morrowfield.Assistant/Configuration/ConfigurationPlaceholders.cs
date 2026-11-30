namespace Morrowfield.Assistant.Configuration;

/// <summary>
/// Recognizes the placeholder settings that ship with the solution, so the application can say it is
/// not configured yet instead of failing later with an unexplained connection error.
/// </summary>
public static class ConfigurationPlaceholders
{
    private const string Marker = "replace-with-your";

    public static bool IsPlaceholder(string value) =>
        value.Contains(Marker, StringComparison.OrdinalIgnoreCase);
}