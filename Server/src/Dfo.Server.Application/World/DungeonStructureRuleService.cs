using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

/// <summary>
/// Chooses the maze a run uses and where it starts, from content and one explicit seed.
/// </summary>
/// <remarks>
/// A pure function of its arguments. It reads no world state and holds none, so a layout can be
/// produced for a character before anything has been committed on that character's behalf, and the
/// same arguments always produce the same layout.
/// <para>
/// The mixing below is written out rather than delegated to <see cref="Random"/>. The framework
/// does not guarantee that a given seed yields the same sequence across runtime versions, and a
/// layout that changes when the runtime is upgraded would break the one property this type exists
/// to provide.
/// </para>
/// </remarks>
internal sealed class DungeonStructureRuleService(IDungeonDefinitionSource dungeons, IDungeonMapDefinitionSource maps,
    IQuestDefinitionSource quests)
    : IDungeonStructureRuleService
{
    public ValueTask<DungeonDefinition?> GetDefinitionAsync(int dungeonId, CancellationToken cancellationToken) =>
        dungeons.GetAsync(dungeonId, cancellationToken);

    public async ValueTask<DungeonMapSelection> SelectMapAsync(
        DungeonLayout layout, MazeCell? from, MazeCell target, CancellationToken cancellationToken) =>
        (await SelectMapCoreAsync(layout, from, target, cancellationToken).ConfigureAwait(false)).Selection;

    private async ValueTask<(DungeonMapSelection Selection, DungeonMapDefinition? Map)> SelectMapCoreAsync(
        DungeonLayout layout, MazeCell? from, MazeCell target, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!layout.Cells.TryGetValue(target, out var cell))
            return (DungeonMapSelection.Refused(DungeonMapSelectionFailure.CellNotFound), null);
        if (layout.Mode is DungeonRunMode.LostLand && cell.MapCandidates.Count == 0)
            return (DungeonMapSelection.Refused(DungeonMapSelectionFailure.NoCompatibleMap), null);
        if (from is { } previous && !layout.CanTraverse(previous, target))
            return (DungeonMapSelection.Refused(DungeonMapSelectionFailure.Disconnected), null);

        var entrance = from is { } source && !layout.IsSeaChaseOpening(source)
            && (layout.Mode as DungeonRunMode.LostLand)?.Plan.IsDeclaredWarp(source, target) != true
            ? DungeonLayout.EntranceFrom(source, target) : DungeonPathDirection.None;
        // The frozen hell replacement still has to satisfy this cell's actual door layout.
        // It never falls back to ordinary resources when its own metadata is unavailable.
        if (layout.Mode is DungeonRunMode.Hell { Plan: var hell } && target == hell.Cell)
        {
            var map = await maps.GetAsync(hell.MapId, cancellationToken).ConfigureAwait(false);
            return map is not null && IsCompatible(map, cell, entrance)
                ? (DungeonMapSelection.Selected(hell.MapId), map)
                : (DungeonMapSelection.Refused(DungeonMapSelectionFailure.NoCompatibleMap), null);
        }
        var boss = layout.Mode is not DungeonRunMode.LostLand && from is not null && target == layout.BossCell;
        var declared = boss ? cell.BossMapCandidates : cell.MapCandidates;
        var salt = unchecked(3 + target.X * 257 + target.Y * 65537 + (int)entrance * 16777619);
        if (declared.Count > 0)
        {
            // Explicit resources are checked for entrance compatibility, not replaced with
            // unrelated pool maps if all declared candidates are incompatible. Preserve repeated
            // map IDs as PVF-declared selection weights while reading each map definition once.
            var loaded = new Dictionary<int, DungeonMapDefinition?>();
            var weightedSlots = new List<int>(declared.Count);
            foreach (var mapId in declared)
            {
                if (!loaded.TryGetValue(mapId, out var map))
                {
                    map = await maps.GetAsync(mapId, cancellationToken).ConfigureAwait(false);
                    loaded.Add(mapId, map);
                }
                // An explicit DGN binding is not a random-pool registration. Native 70
                // get_candidator_map / CheckEntrance use only the arrival mask here.
                if (map is not null && (entrance == DungeonPathDirection.None
                        || map.Connections.Any(pair => (pair.Entrances & entrance) != 0)))
                    weightedSlots.Add(mapId);
            }
            if (weightedSlots.Count == 0)
                return (DungeonMapSelection.Refused(DungeonMapSelectionFailure.NoCompatibleMap), null);
            var pickedExplicitId = weightedSlots[(int)(Mix(layout.Seed, salt) % (uint)weightedSlots.Count)];
            return (DungeonMapSelection.Selected(pickedExplicitId), loaded[pickedExplicitId]);
        }
        var candidates = new Dictionary<int, DungeonMapDefinition>();
        var pool = await maps.ListForDungeonAsync(layout.ContentDungeonId, cancellationToken).ConfigureAwait(false);
        var kind = boss ? DungeonMapKind.Boss : DungeonMapKind.Normal;
        foreach (var map in pool)
        {
            if (from is null ? !map.HasStartArea : map.Kind != kind) continue;
            if (IsCompatible(map, cell, entrance))
                candidates.TryAdd(map.MapId, map);
        }
        if (candidates.Count == 0)
            return (DungeonMapSelection.Refused(DungeonMapSelectionFailure.NoCompatibleMap), null);
        var ordered = candidates.Keys.Order().ToArray();
        var pickedId = ordered[(int)(Mix(layout.Seed, salt) % (uint)ordered.Length)];
        return (DungeonMapSelection.Selected(pickedId), candidates[pickedId]);
    }

    private static bool IsCompatible(DungeonMapDefinition map, DungeonCellDefinition cell,
        DungeonPathDirection entrance) =>
        !cell.HasDeclaredConnections && entrance == DungeonPathDirection.None
        || map.Connections.Any(pair => (!cell.HasDeclaredConnections || pair.Pattern == cell.Connections)
            && (entrance == DungeonPathDirection.None || (pair.Entrances & entrance) != 0));

    public async ValueTask<DungeonLayout?> ResolveAsync(
        int dungeonId,
        DungeonEntryFacts facts,
        int seed,
        CancellationToken cancellationToken) =>
        (await ResolveWithReasonAsync(dungeonId, facts, seed, cancellationToken).ConfigureAwait(false)).Layout;

    public async ValueTask<DungeonLayoutResolution> ResolveWithReasonAsync(
        int dungeonId,
        DungeonEntryFacts facts,
        int seed,
        CancellationToken cancellationToken)
    {
        var topology = await ResolveTopologyWithReasonAsync(dungeonId, facts, seed, cancellationToken).ConfigureAwait(false);
        return topology.Layout is null
            ? topology
            : DungeonLayoutResolution.Resolved(await PrepareLayoutAsync(topology.Layout, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<DungeonLayout?> ResolveTopologyAsync(
        int dungeonId,
        DungeonEntryFacts facts,
        int seed,
        CancellationToken cancellationToken) =>
        (await ResolveTopologyWithReasonAsync(dungeonId, facts, seed, cancellationToken).ConfigureAwait(false)).Layout;

    private async ValueTask<DungeonLayoutResolution> ResolveTopologyWithReasonAsync(
        int dungeonId,
        DungeonEntryFacts facts,
        int seed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var definition = await dungeons.GetAsync(dungeonId, cancellationToken).ConfigureAwait(false);
        if (definition is null || definition.EntryMode != DungeonEntryMode.Maze)
            return DungeonLayoutResolution.Refused(DungeonLayoutResolutionFailure.NotFound);

        var soloQuests = await SoloQuestsAsync(definition, facts, cancellationToken).ConfigureAwait(false);
        var candidate = SelectMaze(definition, facts, seed, soloQuests);
        if (candidate.Maze is null)
            return DungeonLayoutResolution.Refused(candidate.Failure ?? DungeonLayoutResolutionFailure.NotFound);
        var maze = candidate.Maze;
        var purpose = candidate.Purpose;
        ValidateMaze(dungeonId, maze);
        var startCell = Choose(maze.StartCandidates, seed, salt: 1);
        var bossCell = Choose(maze.BossCandidates, seed, salt: 2);

        return DungeonLayoutResolution.Resolved(new DungeonLayout(
            dungeonId,
            maze.Index,
            maze.Width,
            maze.Height,
            startCell,
            bossCell,
            0,
            seed,
            maze.Cells,
            definition.BasisLevel,
            definition.ExperienceWeight,
            purpose, definition.ConsumesFatigue) { NamedMonsterCodes = definition.NamedMonsterCodes, NoGiveupPenalty = definition.NoGiveupPenalty,
                EntryOnlyFatigue = definition.EntryOnlyFatigue, ChampionRates = definition.ChampionRates,
                ClearConditions = maze.ClearConditions, IgnoresDefaultClear = definition.IgnoresDefaultClear,
                BossRoomEntrance = definition.BossRoomEntrance, RandomObjects = maze.InitialObjectSpawns,
                LinkedNextDungeonId = purpose.Kind == DungeonRunPurposeKind.Ordinary ? ChooseLinkedNext(definition.LinkedDungeon, seed) : null,
                Mode = maze.SeaChase is { } chase ? new DungeonRunMode.SeaChase(chase) : DungeonRunMode.Ordinary });
    }

    public async ValueTask<DungeonLayout> PrepareLayoutAsync(DungeonLayout layout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (layout.Mode is DungeonRunMode.Hell { Plan: var hell } && (hell.MapId <= 0 || !layout.Cells.ContainsKey(hell.Cell)))
            throw ConfigurationFailure(layout.DungeonId, layout.MazeIndex,
                "hell replacement requires an occupied cell and a positive map id");
        var startCell = layout.StartCell;
        var (start, startMap) = await SelectMapCoreAsync(layout, null, startCell, cancellationToken).ConfigureAwait(false);
        if (start.MapId is not { } mapId)
            throw ConfigurationFailure(layout.DungeonId, layout.MazeIndex,
                $"start cell ({startCell.X},{startCell.Y}) has no compatible map");
        layout = layout with
        {
            StartRoomMapId = mapId,
            NoGiveupPenalty = layout.NoGiveupPenalty || startMap?.NoGiveupPenalty == true,
        };
        // The five YundyRun start maps are alternate tracks for one locally played run.
        if (layout.Mode is DungeonRunMode.YundyRun)
            return layout;
        if (layout.Mode is DungeonRunMode.LostLand)
        {
            // Exploration uses explicit MAPs and nonlocal transitions. Its unbound PVF boss
            // marker stays on the minimap and is never filled from an ordinary MAP pool.
            foreach (var (coordinate, cell) in layout.Cells)
            {
                if (coordinate == layout.BossCell && cell.MapCandidates.Count == 0) continue;
                if (cell.MapCandidates.Count == 0
                    || (await SelectMapAsync(layout, null, coordinate, cancellationToken).ConfigureAwait(false)).MapId is null)
                    throw ConfigurationFailure(layout.DungeonId, layout.MazeIndex,
                        $"exploration cell ({coordinate.X},{coordinate.Y}) has no explicit compatible map");
            }
            return layout;
        }
        await ValidateReachableMapsAsync(layout, cancellationToken).ConfigureAwait(false);
        return layout with { EntrancePlan = await PlanEntranceAsync(layout, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>
    /// Places each <c>[hunt monster]</c> target of the dungeon's boss room entrance condition in its
    /// own room, drawn from the run's seed.
    /// </summary>
    /// <remarks>
    /// The reference server's rule (ServerS4A21 <c>SpecialDungeonRunCoordinator</c> 558-619, no A21
    /// capture yet): a candidate is an ordinary room -- neither the start nor the boss cell -- whose
    /// map declares the target in <c>[monster condition]</c>, and each target takes a different room.
    /// 2010 places its three residents in three of the rooms that all declare all three; 2016's four
    /// identical targets fill exactly the four rooms declaring them, which are the four cells its
    /// fixed minimap <c>[grid]</c> marks. Only cells with one explicit map are candidates, so the
    /// room a target is placed in is the room the run later builds there.
    /// </remarks>
    private async ValueTask<DungeonEntrancePlan?> PlanEntranceAsync(DungeonLayout layout, CancellationToken cancellationToken)
    {
        if (layout.BossRoomEntrance is not { IsExecutable: true } entrance)
            return null;
        var candidates = new List<(MazeCell Cell, int MapId, IReadOnlyList<int> Codes)>();
        foreach (var (cell, definition) in layout.Cells.OrderBy(pair => pair.Key.Y).ThenBy(pair => pair.Key.X))
        {
            if (cell == layout.StartCell || cell == layout.BossCell
                || definition.MapCandidates.Count == 0
                || definition.MapCandidates.Any(id => id != definition.MapCandidates[0]))
                continue;
            var map = await maps.GetAsync(definition.MapCandidates[0], cancellationToken).ConfigureAwait(false);
            if (map is { Kind: DungeonMapKind.Normal, ConditionalMonsterCodes.Count: > 0 })
                candidates.Add((cell, map.MapId, map.ConditionalMonsterCodes));
        }
        var targets = new List<DungeonEntranceTarget>();
        for (var index = 0; index < entrance.Hunts.Count; index++)
        {
            var code = entrance.Hunts[index].Code;
            var fitting = candidates.Where(candidate => candidate.Codes.Contains(code)).ToArray();
            if (fitting.Length == 0)
                return null;
            var picked = fitting[(int)(Mix(layout.Seed, salt: 0x45_4E_54 + index) % (uint)fitting.Length)];
            candidates.Remove(picked);
            targets.Add(new(code, picked.Cell, picked.MapId));
        }
        return new DungeonEntrancePlan(entrance.SummonCode, targets.AsReadOnly()) { SummonCount = entrance.SummonCount };
    }

    /// <summary>Content syntax is read globally; run semantics belong only to the selected maze.</summary>
    private static void ValidateMaze(int dungeonId, MazeDefinition maze)
    {
        if (maze.ConfigurationError is { } error)
            throw ConfigurationFailure(dungeonId, maze.Index, error);
        if (maze.Width == 0 || maze.Height == 0 || maze.Cells.Count == 0)
            throw ConfigurationFailure(dungeonId, maze.Index, "maze size and occupied cells must be nonempty");
        foreach (var (coordinate, cell) in maze.Cells)
        {
            if (coordinate.X >= maze.Width || coordinate.Y >= maze.Height)
                throw ConfigurationFailure(dungeonId, maze.Index,
                    $"occupied cell ({coordinate.X},{coordinate.Y}) is outside the maze size");
            if (cell.HasDeclaredConnections && (cell.Connections == DungeonPathDirection.None
                    || (cell.Connections & ~DungeonPathDirection.All) != 0))
                throw ConfigurationFailure(dungeonId, maze.Index,
                    $"occupied cell ({coordinate.X},{coordinate.Y}) has an invalid door pattern");
            if (cell.MapCandidates.Concat(cell.BossMapCandidates).Any(id => id <= 0))
                throw ConfigurationFailure(dungeonId, maze.Index,
                    $"cell ({coordinate.X},{coordinate.Y}) has an invalid map candidate id");
        }
        ValidateCandidates(maze.StartCandidates, "start");
        ValidateCandidates(maze.BossCandidates, "boss");

        void ValidateCandidates(IReadOnlyList<MazeCell> candidates, string kind)
        {
            if (candidates.Count == 0)
                throw ConfigurationFailure(dungeonId, maze.Index, $"{kind} candidates are empty");
            foreach (var cell in candidates)
                if (cell.X >= maze.Width || cell.Y >= maze.Height || !maze.Cells.ContainsKey(cell))
                    throw ConfigurationFailure(dungeonId, maze.Index,
                        $"{kind} cell ({cell.X},{cell.Y}) declares no room within the maze");
        }
    }

    /// <summary>
    /// Refuse incompatible content before paying for entry. This checks candidates; each cell's
    /// actual map remains selected only on its first visit and retained by the run thereafter.
    /// </summary>
    private async ValueTask ValidateReachableMapsAsync(DungeonLayout layout, CancellationToken token)
    {
        var reachable = new HashSet<MazeCell> { layout.StartCell };
        var pending = new Queue<MazeCell>();
        pending.Enqueue(layout.StartCell);
        while (pending.TryDequeue(out var source))
        {
            token.ThrowIfCancellationRequested();
            if (source == layout.BossCell) continue;
            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                var x = source.X + dx;
                var y = source.Y + dy;
                if (x < 0 || x >= layout.Width || y < 0 || y >= layout.Height) continue;
                var target = new MazeCell((byte)x, (byte)y);
                if (!layout.CanTraverse(source, target)) continue;
                // Already generated cells retain their MAP on return; a MAP may support
                // the first arrival direction without supporting the reverse re-entry.
                // This proves one generation route; actual first moves still validate theirs.
                if (reachable.Contains(target)) continue;
                var selected = await SelectMapAsync(layout, source, target, token).ConfigureAwait(false);
                if (selected.MapId is null)
                    throw ConfigurationFailure(layout.DungeonId, layout.MazeIndex,
                        $"cell ({target.X},{target.Y}) has no compatible map for entrance "
                        + $"'{DungeonLayout.EntranceFrom(source, target)}'");
                if (reachable.Add(target)) pending.Enqueue(target);
            }
        }
        if (!reachable.Contains(layout.BossCell))
            throw ConfigurationFailure(layout.DungeonId, layout.MazeIndex,
                $"boss cell ({layout.BossCell.X},{layout.BossCell.Y}) is unreachable from the start");
        if (layout.Mode is DungeonRunMode.SeaChase(var chase))
        {
            var hidden = await SelectMapAsync(layout, layout.BossCell, chase.HiddenBossCell, token).ConfigureAwait(false);
            if (hidden.MapId is null)
                throw ConfigurationFailure(layout.DungeonId, layout.MazeIndex,
                    $"hidden boss cell ({chase.HiddenBossCell.X},{chase.HiddenBossCell.Y}) has no compatible map");
        }
    }

    private static InvalidDataException ConfigurationFailure(int dungeonId, int mazeIndex, string detail) =>
        new($"Dungeon '{dungeonId}' maze '{mazeIndex}': {detail}.");

    /// <remarks>
    /// Candidate partition precedes random choice. An interactive entry sees only ordinary mazes;
    /// an ordinary rechallenge retains that partition. A directed entry sees only quest
    /// connections its active/cleared state and difficulty make eligible. The seed therefore
    /// varies a layout only inside one semantic candidate set and
    /// cannot turn an ordinary entry into a quest run.
    /// </remarks>
    /// <summary>
    /// The connected quests whose maze a party of more than one may not take (70
    /// <c>GetAppropriateMaze</c> @ 0x082FF128 skips <c>[cant giveup]</c> 1 quests for a party).
    /// </summary>
    private async ValueTask<IReadOnlySet<int>> SoloQuestsAsync(
        DungeonDefinition definition, DungeonEntryFacts facts, CancellationToken cancellationToken)
    {
        if (facts.PartyMemberCount <= 1)
            return new HashSet<int>();
        var solo = new HashSet<int>();
        var connected = definition.Mazes.Select(maze => maze.QuestConnection).Append(definition.QuestConnection)
            .OfType<DungeonQuestConnection>().Select(connection => connection.QuestId).Distinct();
        foreach (var questId in connected)
            if ((await quests.GetAsync(questId, cancellationToken).ConfigureAwait(false))?.RestrictsQuestMazeToSolo == true)
                solo.Add(questId);
        return solo;
    }

    private readonly record struct MazeSelection(
        MazeDefinition? Maze,
        DungeonRunPurpose Purpose,
        DungeonLayoutResolutionFailure? Failure = null)
    {
        public static MazeSelection Selected(MazeDefinition maze, DungeonRunPurpose purpose) => new(maze, purpose);
        public static MazeSelection Refused(DungeonLayoutResolutionFailure failure) => new(null, default, failure);
    }

    private static MazeSelection SelectMaze(
        DungeonDefinition definition,
        DungeonEntryFacts facts,
        int seed,
        IReadOnlySet<int>? soloQuests = null)
    {
        soloQuests ??= new HashSet<int>();
        if (facts.RequiredMazeIndex is { } required)
        {
            var requiredMaze = definition.Mazes.SingleOrDefault(x => x.Index == required);
            return requiredMaze is null || requiredMaze.QuestConnection is not null || definition.QuestConnection is not null
                ? MazeSelection.Refused(DungeonLayoutResolutionFailure.NotFound)
                : MazeSelection.Selected(requiredMaze, DungeonRunPurpose.Ordinary);
        }
        var connected = definition.Mazes
            .Select(maze => (Maze: maze, Connection: maze.QuestConnection ?? definition.QuestConnection))
            .Where(candidate => candidate.Connection is not null)
            .ToArray();

        if (facts.Intent.Kind == DungeonEntryIntentKind.Interactive
            || facts.Intent.Kind is DungeonEntryIntentKind.OrdinaryRechallenge or DungeonEntryIntentKind.LinkedContinuation
                && facts.Intent.DirectedDungeonId == definition.DungeonId)
        {
            var ordinary = definition.Mazes
                .Where(maze => maze.QuestConnection is null && definition.QuestConnection is null)
                .ToArray();
            return ChooseMaze(ordinary, seed, DungeonRunPurpose.Ordinary);
        }

        if (facts.Intent.DirectedDungeonId != definition.DungeonId)
            return MazeSelection.Refused(DungeonLayoutResolutionFailure.NotFound);

        if (facts.Intent.Kind == DungeonEntryIntentKind.Cycle)
        {
            if (facts.Intent.CycleQuestId is not { } questId
                || !facts.ActiveQuestIds.Contains(questId)) return MazeSelection.Refused(DungeonLayoutResolutionFailure.NotFound);
            var candidates = connected.Where(candidate => candidate.Connection!.QuestId == questId
                && candidate.Connection.State == DungeonQuestConnectionState.Active
                && IsEligible(candidate.Connection, facts)).ToArray();
            if (candidates.Length == 0) return MazeSelection.Refused(DungeonLayoutResolutionFailure.NotFound);
            var cycle = candidates[(int)(Mix(seed, salt: 0) % (uint)candidates.Length)];
            return MazeSelection.Selected(cycle.Maze, new DungeonRunPurpose(DungeonRunPurposeKind.Cycle, questId, cycle.Connection!.State));
        }

        if (connected.Length == 0)
            return ChooseMaze(definition.Mazes, seed, DungeonRunPurpose.Ordinary);

        // 70 GetAppropriateMaze @ 0x082FF128 looks for an in-progress quest's maze first and only
        // then for a cleared quest's, so a quest being done is never pre-empted by an older one.
        var matched = connected
            .Where(candidate => IsEligible(candidate.Connection!, facts))
            .ToArray();
        if (matched.Any(candidate => candidate.Connection!.State == DungeonQuestConnectionState.Active))
            matched = matched.Where(candidate => candidate.Connection!.State == DungeonQuestConnectionState.Active).ToArray();
        if (matched.Length == 0)
        {
            // Story dungeons such as DGN 516 (quest 2359), DGN 501, DGN 1001, and DGN 1006 omit
            // [quest connection] for quests that intentionally run on the ordinary maze (maze 0).
            // Match 70 GetAppropriateMaze by falling back to ordinary mazes when no quest maze matches.
            var ordinary = definition.Mazes
                .Where(maze => maze.QuestConnection is null && definition.QuestConnection is null)
                .ToArray();
            return ChooseMaze(ordinary, seed, DungeonRunPurpose.Ordinary);
        }

        var eligible = matched
            .Where(candidate => !soloQuests.Contains(candidate.Connection!.QuestId))
            .ToArray();
        if (eligible.Length == 0)
            return MazeSelection.Refused(DungeonLayoutResolutionFailure.SoloQuestRequired);

        var selected = eligible[(int)(Mix(seed, salt: 0) % (uint)eligible.Length)];
        return MazeSelection.Selected(
            selected.Maze,
            DungeonRunPurpose.QuestLinked(
                selected.Connection!.QuestId,
                selected.Connection.State));
    }

    private static MazeSelection ChooseMaze(
        IReadOnlyList<MazeDefinition> candidates,
        int seed,
        DungeonRunPurpose purpose) =>
        candidates.Count == 0
            ? MazeSelection.Refused(DungeonLayoutResolutionFailure.NotFound)
            : MazeSelection.Selected(candidates[(int)(Mix(seed, salt: 0) % (uint)candidates.Count)], purpose);

    private static bool IsEligible(
        DungeonQuestConnection connection,
        DungeonEntryFacts facts) =>
        (connection.MinimumDifficulty < 0 || (int)facts.Difficulty >= connection.MinimumDifficulty)
        && (connection.State == DungeonQuestConnectionState.Active
            ? facts.ActiveQuestIds.Contains(connection.QuestId)
            : facts.ClearedQuestIds.Contains(connection.QuestId));

    internal static int? ChooseLinkedNext(LinkedDungeonDefinition? linked, int seed)
    {
        if (linked is null || linked.Next.Count == 0)
            return null;

        long candidateWeight = 0;
        foreach (var entry in linked.Next)
        {
            if (entry.DungeonId > 0 && entry.Condition == -1 && entry.Weight > 0)
                candidateWeight += entry.Weight;
        }

        if (candidateWeight <= 0)
            return null;

        var totalWeight = candidateWeight + (linked.NoSelectionWeight > 0 ? linked.NoSelectionWeight : 0);
        var roll = (long)(Mix(seed, salt: 0x4C_4E_4B) % (ulong)totalWeight);
        foreach (var entry in linked.Next)
        {
            if (entry.DungeonId <= 0 || entry.Condition != -1 || entry.Weight <= 0)
                continue;
            if (roll < entry.Weight)
                return entry.DungeonId;
            roll -= entry.Weight;
        }

        return null;
    }

    private static MazeCell Choose(IReadOnlyList<MazeCell> candidates, int seed, int salt) =>
        candidates.Count switch
        {
            0 => default,
            1 => candidates[0],
            _ => candidates[(int)(Mix(seed, salt) % (uint)candidates.Count)],
        };

    /// <summary>A fixed integer mix, so the same seed and salt always select the same candidate.</summary>
    private static uint Mix(int seed, int salt)
    {
        var value = unchecked((uint)seed * 2654435761u + (uint)salt * 2246822519u);
        value ^= value >> 15;
        value = unchecked(value * 2654435761u);
        value ^= value >> 13;
        return value;
    }
}
