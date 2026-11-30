namespace Morrowfield.Retrieval;

/// <summary>
/// How candidates are found. Each mode is a named, explicit setting, so a run can be repeated and
/// an evaluation can measure exactly the configuration that is served.
/// </summary>
public enum RetrievalMode
{
    /// <summary>
    /// Ranks by similarity between the query embedding and the content embeddings. Finds content
    /// that means the same thing in different words.
    /// </summary>
    Vector,

    /// <summary>
    /// Ranks by full-text matching on the content. Rewards exact terms such as a defect code.
    /// </summary>
    Keyword,

    /// <summary>
    /// Runs the vector and keyword queries together and merges their rankings.
    /// </summary>
    Hybrid
}