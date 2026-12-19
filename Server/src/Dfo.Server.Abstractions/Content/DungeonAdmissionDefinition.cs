namespace Dfo.Server.Abstractions.Content;

/// <summary>Admission metadata independent of a maze or specialized run structure.</summary>
public sealed record DungeonAdmissionDefinition(int DungeonId, string ArchivePath, byte MinimumRequiredLevel,
    bool ConsumesFatigue, IReadOnlyList<byte>? SupportedDifficulties, bool HasStoryMode,
    IReadOnlyList<DungeonRequiredItem> RequiredItems, IReadOnlyList<DungeonRequiredItem> EventRequiredItems,
    bool ProhibitsPractice, int? PartyLimit)
{
    /// <summary>Maze connections declared by story maps that also have a separate ordinary maze.</summary>
    public IReadOnlyList<int> StoryMazeQuestIds { get; init; } = [];
    /// <summary>Quest identifiers that expose this dungeon via <c>worldmap/*.wdm</c> <c>[in progress]</c>.</summary>
    public IReadOnlyList<int> InProgressQuestIds { get; init; } = [];
    /// <summary>Predecessor dungeon IDs declared by <c>[linked dungeon] [prev]</c>; non-empty requires linked continuation.</summary>
    public IReadOnlyList<int> LinkedPreviousDungeonIds { get; init; } = [];

    public static DungeonAdmissionDefinition From(DungeonDefinition d) => new(d.DungeonId, d.ArchivePath,
        d.MinimumRequiredLevel, d.ConsumesFatigue, d.SupportedDifficulties, d.HasStoryMode,
        d.RequiredItems, d.EventRequiredItems, d.ProhibitsPractice, d.PartyLimit)
    {
        StoryMazeQuestIds = ReadStoryMazeQuestIds(d.HasStoryMode, d.QuestConnection, d.Mazes, d.StoryModeQuestIds),
        InProgressQuestIds = d.InProgressQuestIds,
        LinkedPreviousDungeonIds = d.LinkedDungeon?.PreviousDungeonIds ?? [],
    };

    private static IReadOnlyList<int> ReadStoryMazeQuestIds(bool hasStoryMode,
        DungeonQuestConnection? dungeonConnection, IReadOnlyList<MazeDefinition> mazes,
        IReadOnlyList<int> storyModeQuestIds)
    {
        if (!hasStoryMode || dungeonConnection is not null || !mazes.Any(maze => maze.QuestConnection is null))
            return [];

        return mazes.Select(maze => maze.QuestConnection).OfType<DungeonQuestConnection>()
            .Select(connection => connection.QuestId)
            .Concat(storyModeQuestIds)
            .Distinct().Order().ToArray();
    }
}
public interface IDungeonAdmissionDefinitionSource
{
    ValueTask<DungeonAdmissionDefinition?> GetAdmissionAsync(int dungeonId, CancellationToken ct);
}
public interface IDungeonAdmissionRuleService
{
    ValueTask<DungeonAdmissionDefinition?> GetAsync(int dungeonId, CancellationToken ct);
    ValueTask<IReadOnlySet<int>> OrdinaryOpeningQuestsAsync(DungeonAdmissionDefinition definition, CancellationToken ct);
}
