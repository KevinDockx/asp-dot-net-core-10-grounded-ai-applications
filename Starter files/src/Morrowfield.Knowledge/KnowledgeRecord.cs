namespace Morrowfield.Knowledge;

public class KnowledgeRecord
{
    public required string DocumentId { get; set; }
    public required string ChunkId { get; set; }
    public required string Title { get; set; }
    public required string Section { get; set; }
    public required string Content { get; set; }
    public ReadOnlyMemory<float> ContentVector { get; set; }
    public required string PlantId { get; set; }
    public required string DocumentStatus { get; set; }
    public required List<string> AllowedGroupIds { get; set; }
    public required int Revision { get; set; }
    public required string SourceUri { get; set; }
    public required string ContentHash { get; set; }
}
