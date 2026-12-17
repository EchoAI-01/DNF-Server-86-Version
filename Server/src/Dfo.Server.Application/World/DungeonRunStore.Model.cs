using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Data.World;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Parties;

namespace Dfo.Server.Application.World;

internal sealed partial class DungeonRunStore
{
    private sealed class DungeonRunAggregate
    {
        private readonly IPartyService parties;
        private readonly ImmutableArray<DungeonRunParticipant> entryParticipants;
        // The entry roster: accounts of who entered, and the bound that keeps anyone else out of the
        // membership. It is not the membership; the party answers that.
        private readonly ImmutableDictionary<CharacterId, DungeonRunParticipant> entryRoster;
        // Fixed to the entrants at entry; only each entrant's progress changes.
        private readonly ImmutableDictionary<CharacterId, ParticipantProgress> progressByCharacter;
        private readonly List<DungeonKillRecord> kills = [];
        private ImmutableArray<DungeonKillRecord>? killsView;
        private PartyMembershipSnapshot? membershipSeen;
        private ImmutableArray<DungeonRunParticipant> participantsSeen;
        private CellFacts? cellFacts;
        private int nextGroundItemNumber = 1;
        private readonly DropMaterializationRule materialization;

        public DungeonRunAggregate(
            DungeonRunId runId,
            PartyKey partyKey,
            IPartyService parties,
            ImmutableArray<DungeonRunParticipant> participants,
            DungeonLayout layout,
            DungeonDifficulty difficulty,
            DateTimeOffset startedAt,
            DungeonCellSeed initialCell, DropMaterializationRule materialization)
        {
            this.materialization = materialization;
            this.RunId = runId;
            this.PartyKey = partyKey;
            this.parties = parties;
            this.entryParticipants = participants;
            this.Layout = layout;
            this.ModeState = layout.Mode switch
            {
                DungeonRunMode.LostLand => new DungeonRunModeState.LostLand(new()),
                DungeonRunMode.AdventurerVacation => new DungeonRunModeState.AdventurerVacation(),
                DungeonRunMode.TreasureCity => new DungeonRunModeState.TreasureCity([]),
                _ => null,
            };
            this.Difficulty = difficulty;
            this.StartedAt = startedAt;
            this.CurrentCell = layout.StartCell;
            this.Cells = new Dictionary<MazeCell, DungeonCellAggregate>
            {
                [initialCell.Cell] = this.CreateCell(initialCell),
            };
            this.VisitedCells = ImmutableHashSet.Create(layout.StartCell);
            this.entryRoster = participants.ToImmutableDictionary(participant => participant.CharacterId);
            this.progressByCharacter = participants.ToImmutableDictionary(
                participant => participant.CharacterId,
                _ => new ParticipantProgress());
        }

        // A21 resolves ground objects across retained rooms by number alone.
        // Keep the wire identity unique for this run, even after pickup or a room revisit.
        public DungeonCellAggregate CreateCell(DungeonCellSeed seed) =>
            new(seed, this.AllocateGroundItemNumbers, this.materialization);

        // An exhausted run stops materializing rather than failing a kill.
        private (int First, int Granted) AllocateGroundItemNumbers(int count)
        {
            var granted = this.materialization.AdmitGroundItemNumbers(this.nextGroundItemNumber, count);
            var first = this.nextGroundItemNumber;
            this.nextGroundItemNumber += granted;
            return (first, granted);
        }

        public DungeonRunId RunId { get; }
        public PartyKey PartyKey { get; }

        public bool HasEpicPieceShop => ModeState is DungeonRunModeState.Hell { EpicPieceShopSpawned: true }
            && Layout.Mode is DungeonRunMode.Hell hell && hell.Plan.Cell == CurrentCell;

        /// <summary>The run's members: its party's current members who entered it, with the party's slots and leader.</summary>
        public ImmutableArray<DungeonRunParticipant> Participants
        {
            get
            {
                var membership = this.parties.FindByKey(this.PartyKey);
                if (membership is null)
                    return [];
                // Only who is in which slot and who leads shape the answer, and parties change
                // far less often than runs are viewed.
                if (this.membershipSeen is { } seen
                    && seen.LeaderCharacterId == membership.LeaderCharacterId
                    && seen.Members.AsSpan().SequenceEqual(membership.Members.AsSpan()))
                    return this.participantsSeen;
                var members = ImmutableArray.CreateBuilder<DungeonRunParticipant>(membership.Members.Length);
                foreach (var member in membership.Members)
                    if (this.entryRoster.TryGetValue(member.CharacterId, out var entered))
                        members.Add(entered with
                        {
                            Slot = member.Slot,
                            IsLeader = member.CharacterId == membership.LeaderCharacterId,
                        });
                this.participantsSeen = members.DrainToImmutable();
                this.membershipSeen = membership;
                return this.participantsSeen;
            }
        }
        public int EntryParticipantCount => this.entryParticipants.Length;

        /// <summary>Everyone who entered, in entry order.</summary>
        public IEnumerable<CharacterId> EntrantIds =>
            this.entryParticipants.Select(participant => participant.CharacterId);
        public DungeonRunParticipant Leader =>
            this.Participants.Single(participant => participant.IsLeader);
        public DateTimeOffset? ClearedAt { get; set; }
        public int? SecretShopNpcId { get; set; }
        public ImmutableArray<DungeonClearParticipant> ClearParticipants { get; set; } = [];
        public DungeonLayout Layout { get; }
        public DungeonRunModeState? ModeState { get; set; }
        // Lost Land views of the slot; only a Lost Land run has one, so writes assume it.
        public LostLandFeverState? LostLandFever
        {
            get => (this.ModeState as DungeonRunModeState.LostLand)?.Fever;
            set => this.ModeState = (DungeonRunModeState.LostLand)this.ModeState! with { Fever = value! };
        }
        public LostLandExplorationState? LostLandExploration
        {
            get => (this.ModeState as DungeonRunModeState.LostLand)?.Exploration;
            set => this.ModeState = (DungeonRunModeState.LostLand)this.ModeState! with { Exploration = value };
        }
        public DungeonDifficulty Difficulty { get; }
        public DateTimeOffset StartedAt { get; }
        public MazeCell CurrentCell { get; set; }
        public int CurrentRoomMapId => this.Cells[this.CurrentCell].MapId;
        public Dictionary<MazeCell, DungeonCellAggregate> Cells { get; }
        public long RoomVersion { get; set; }
        public long EntryRevision { get; set; } = 1;
        public long RuntimeRevision { get; set; }
        public ImmutableHashSet<MazeCell> VisitedCells { get; set; }
        public Dictionary<CharacterId, DungeonKillExperienceSummary> KillExperiences { get; } = [];

        public RunClaims Claims { get; } = new();
        public HashSet<ParticipantEffectKey> CompletedKillEffects { get; } = [];
        // Derived from committed deaths: no second mutable element-state container to drift.
        public IEnumerable<int> KilledMonsterCodes => this.kills.Select(x => x.MonsterCode);
        public HashSet<CharacterId> BuffParticipants { get; } = [];
        public HashSet<CharacterId> ReadyParticipants { get; } = [];

        public HashSet<CharacterId> DeadParticipants { get; } = [];
        public Dictionary<CharacterId, int> RevivalCounts { get; } = [];
        public Dictionary<CharacterId, int> RevivalCoinPayments { get; } = [];
        public List<DungeonCardSelection> CardSelections { get; } = [];
        public HashSet<ClearRewardCardKind> RevealedCardKinds { get; } = [];

        public void RecordKill(DungeonKillRecord kill)
        {
            foreach (var existing in this.kills)
                if (existing.Actor == kill.Actor)
                    throw new InvalidOperationException("One dungeon actor cannot die twice.");
            this.kills.Add(kill);
            this.killsView = null;
        }

        public IReadOnlyList<DungeonCardSelection> PublishedCardSelections() =>
            this.PublishedCardSelections(this.Participants);

        private IReadOnlyList<DungeonCardSelection> PublishedCardSelections(
            ImmutableArray<DungeonRunParticipant> members) =>
            this.CardSelections.Count == 0 || this.RevealedCardKinds.Count == 0 ? [] :
            [.. this.CardSelections
                .Where(selection => this.RevealedCardKinds.Contains(selection.Kind)
                    && members.Any(member => member.CharacterId == selection.CharacterId))
                .OrderBy(selection => selection.Kind)
                .ThenBy(selection => selection.Index)];

        public bool IsMember(CharacterId characterId) =>
            this.Participants.Any(participant => participant.CharacterId == characterId);

        /// <summary>Whether the character entered this run and has not departed it yet.</summary>
        public bool HoldsRunState(CharacterId characterId) =>
            this.progressByCharacter.TryGetValue(characterId, out var progress) && !progress.Released;

        /// <summary>Everyone still holding state in this run: current members first, by slot.</summary>
        public CharacterId[] Unreleased() =>
            [.. this.Participants.OrderBy(participant => participant.Slot)
                .Select(participant => participant.CharacterId)
                .Concat(this.entryParticipants.OrderBy(participant => participant.Slot)
                    .Select(participant => participant.CharacterId))
                .Distinct()
                .Where(this.HoldsRunState)];

        public ParticipantProgress ProgressFor(CharacterId characterId) =>
            this.progressByCharacter[characterId];

        public DungeonEntryChange EntryChange(
            DungeonEntryChangeKind kind,
            CharacterId viewer) =>
            new(
                kind,
                this.ViewFor(viewer),
                this.EntryRevision,
                [.. this.Participants
                    .OrderBy(participant => participant.Slot)
                    .Select(participant => participant.CharacterId)]);

        /// <remarks>
        /// Asked of every view and the same for all of them, so it is kept while no room changed and
        /// no room was added, replaced or removed; checking costs a walk over the rooms.
        /// </remarks>
        private CellFacts CellFactsNow()
        {
            if (this.cellFacts is { } kept && kept.Seen.Length == this.Cells.Count)
            {
                var index = 0;
                var same = true;
                foreach (var cell in this.Cells.Values)
                {
                    var (seen, version) = kept.Seen[index++];
                    if (!ReferenceEquals(seen, cell) || version != cell.Version) { same = false; break; }
                }
                if (same) return kept;
            }

            var seenNow = new (DungeonCellAggregate, long)[this.Cells.Count];
            var cleared = ImmutableHashSet.CreateBuilder<MazeCell>();
            var clearedMaps = ImmutableHashSet.CreateBuilder<int>();
            var destroyed = ImmutableArray.CreateBuilder<int>();
            var hellDefeated = false;
            var at = 0;
            foreach (var (key, cell) in this.Cells)
            {
                seenNow[at++] = (cell, cell.Version);
                if (cell.IsCleared)
                {
                    cleared.Add(key);
                    clearedMaps.Add(cell.MapId);
                }
                hellDefeated |= cell.HellPartyDefeated;
                cell.AddDestroyedObjectCodes(destroyed);
            }
            return this.cellFacts = new CellFacts(seenNow, cleared.ToImmutable(), hellDefeated,
                destroyed.ToImmutable(), clearedMaps.ToImmutable());
        }

        public DungeonRunState ViewFor(CharacterId characterId)
        {
            var progress = this.ProgressFor(characterId);
            var members = this.Participants;
            DungeonRunParticipant? viewer = null;
            foreach (var member in members)
            {
                if (member.CharacterId != characterId) continue;
                if (viewer is not null) throw new InvalidOperationException("A run member appears twice.");
                viewer = member;
            }
            var facts = this.CellFactsNow();
            var current = this.Cells[this.CurrentCell];
            return new DungeonRunState(
                this.Layout,
                this.CurrentCell,
                this.CurrentRoomMapId,
                this.VisitedCells,
                this.StartedAt,
                this.Difficulty,
                progress.IsSettled,
                progress.ClearRewardCards,
                this.RunId,
                this.RoomVersion,
                viewer ?? throw new InvalidOperationException("The viewer is not a member of this run."),
                members,
                this.EntryRevision,
                Frozen(this.ReadyParticipants),
                current.ClearOpen,
                this.RuntimeRevision,
                this.PublishedCardSelections(members),
                progress.CardLayoutOpen,
                current.Snapshot())
            {
                PartyKey = this.PartyKey,
                DeadParticipants = Frozen(this.DeadParticipants),
                RevivalCounts = Frozen(this.RevivalCounts),
                RevivalCoinPayments = Frozen(this.RevivalCoinPayments),
                EntryPurposeOwner = this.entryParticipants.Single(participant => participant.IsLeader),
                Kills = this.killsView ??= [.. this.kills],
                ClearedAt = this.ClearedAt,
                SecretShop = !progress.Released && this.SecretShopNpcId is { } shopNpc && !progress.SecretShopItems.IsEmpty
                    ? new(shopNpc, progress.SecretShopItems) : null,
                ClearParticipants = this.ClearParticipants,
                ClearedCells = facts.ClearedCells,
                HellPartyDefeated = facts.HellPartyDefeated,
                EpicPieceShopAvailable = this.HasEpicPieceShop && progress.EpicPieceOffer is not { Completed: true },
                DestroyedObjectCodes = facts.DestroyedObjectCodes,
                ClearedRoomMapIds = facts.ClearedRoomMapIds,
                KillExperience = this.KillExperiences.GetValueOrDefault(characterId) ?? new(),
                ModeState = this.ModeState,
            };
        }
    }

    /// <summary>What every view of a run says about all its rooms, as of the rooms' versions.</summary>
    private sealed record CellFacts(
        (DungeonCellAggregate Cell, long Version)[] Seen,
        ImmutableHashSet<MazeCell> ClearedCells,
        bool HellPartyDefeated,
        ImmutableArray<int> DestroyedObjectCodes,
        ImmutableHashSet<int> ClearedRoomMapIds);

    private static ImmutableHashSet<T> Frozen<T>(HashSet<T> set) =>
        set.Count == 0 ? ImmutableHashSet<T>.Empty : set.ToImmutableHashSet();

    private static ImmutableDictionary<TKey, TValue> Frozen<TKey, TValue>(Dictionary<TKey, TValue> map)
        where TKey : notnull =>
        map.Count == 0 ? ImmutableDictionary<TKey, TValue>.Empty : map.ToImmutableDictionary();

    /// <summary>Reservations and deadlines that exist only while this run does.</summary>
    private sealed class RunClaims
    {
        public Dictionary<RoomActorId, long> Deaths { get; } = [];
        public Dictionary<ParticipantEffectKey, long> KillEffects { get; } = [];
        public Dictionary<CharacterId, long> Settlements { get; } = [];
        public Dictionary<GroundDropClaimKey, long> GroundDrops { get; } = [];
        public HashSet<GroundDropClaimKey> PreparedGroundDrops { get; } = [];
        public Dictionary<ClearRewardCardClaimKey, ClearRewardReservation> Cards { get; } = [];
        public HashSet<ClearRewardCardClaimKey> PreparedCards { get; } = [];
        public DateTimeOffset? WipeDeadline { get; set; }
        public DateTimeOffset? ClearReturnDeadline { get; set; }

        /// <summary>
        /// Drops what the removed run no longer honours. A prepared pickup or card keeps its entry: its
        /// transaction already captured this run and finishes on it after the run left the directory.
        /// </summary>
        public void ReleaseOnRemoval()
        {
            this.Deaths.Clear();
            this.KillEffects.Clear();
            this.Settlements.Clear();
            this.GroundDrops.Clear();
            foreach (var key in this.Cards.Keys.Where(key => !this.PreparedCards.Contains(key)).ToArray())
                this.Cards.Remove(key);
            this.WipeDeadline = null;
            this.ClearReturnDeadline = null;
        }
    }

    private sealed class DungeonCellAggregate
    {
        private readonly DungeonCellObjectState[] objects;
        private IReadOnlyList<DungeonRoomMechanismState> mechanisms = [];
        private bool mechanismBlocksClear;
        private long revision;
        private bool clearOpen;

        // The published snapshot, built once per state: every view of the run carries it, and a
        // kill alone asks for it several times over. Whatever the snapshot shows changes only
        // through this class, and each change drops it.
        private DungeonCellState? snapshot;

        public IReadOnlyList<DungeonRoomMechanismState> Mechanisms
        {
            get => this.mechanisms;
            set { this.mechanisms = Sealed(value); this.Changed(); }
        }

        public bool MechanismBlocksClear
        {
            get => this.mechanismBlocksClear;
            set { this.mechanismBlocksClear = value; this.Changed(); }
        }
        public readonly Dictionary<int, long> ObjectReservations = [];
        public readonly Dictionary<int, Queue<int>> ObjectQueues;
        private readonly Dictionary<ushort, DungeonCellActorState> actors;
        private readonly Dictionary<int, DungeonCellHellGroupState> hellGroups;
        private readonly Dictionary<ushort, DungeonGroundItem> groundItems;
        private readonly Func<int, (int First, int Granted)> allocateGroundItemNumbers;
        private readonly DropMaterializationRule materialization;
        private readonly ImmutableHashSet<CharacterId> fatigueBurnedBy;
        private readonly DropDrawMultipliers drawMultipliers;

        public DungeonCellAggregate(DungeonCellSeed seed, Func<int, (int First, int Granted)> allocateGroundItemNumbers, DropMaterializationRule materialization)
        {
            this.materialization = materialization;
            this.fatigueBurnedBy = seed.FatigueBurnedBy;
            this.drawMultipliers = seed.DrawMultipliers;
            this.MechanismBlocksClear = seed.MechanismBlocksClear;
            this.Mechanisms = seed.Mechanisms.Select(definition => new DungeonRoomMechanismState(definition)).ToArray();
            this.objects = seed.Objects.Select(obj => obj with { PendingLoot = Sealed(obj.PendingLoot) }).ToArray();
            this.ObjectQueues = this.objects.Select((value, index) => (value, index))
                .Where(entry => !entry.value.IsConsumed)
                .GroupBy(entry => entry.value.Object.Code)
                .ToDictionary(group => group.Key, group => new Queue<int>(group.Select(entry => entry.index)));
            this.actors = seed.Actors.ToDictionary(
                actor => actor.Sequence,
                actor => actor with { PendingLoot = Sealed(actor.PendingLoot) });
            this.hellGroups = seed.HellGroups.ToDictionary(group => group.GroupIndex,
                group => group with { ActorSequences = Sealed(group.ActorSequences), PendingLoot = Sealed(group.PendingLoot) });
            foreach (var group in this.hellGroups.Values)
                if (group.ActorSequences.Count == 0 || group.ActorSequences.Distinct().Count() != group.ActorSequences.Count
                    || group.ActorSequences.Any(sequence => !this.actors.TryGetValue(sequence, out var actor)
                        || !actor.IsHellTemplate || actor.HellGroupIndex != group.GroupIndex))
                    throw new InvalidDataException("Hell reward group membership does not match cell actors.");
            if (this.actors.Values.Any(actor => actor.IsHellTemplate && (actor.HellGroupIndex is not { } id
                || !this.hellGroups.TryGetValue(id, out var group) || !group.ActorSequences.Contains(actor.Sequence))))
                throw new InvalidDataException("Hell cell actor has no reward group.");
            this.allocateGroundItemNumbers = allocateGroundItemNumbers;
            var (first, granted) = allocateGroundItemNumbers(seed.GroundItems.Count);
            // A room is published whole or not at all; only a death may land part of its drops.
            if (granted < seed.GroundItems.Count)
                throw new InvalidOperationException(
                    "The dungeon run exhausted its stable ground-item number space.");
            this.groundItems = seed.GroundItems
                .Select((item, index) => item with { Number = checked((ushort)(first + index)) })
                .ToDictionary(item => item.Number);
            this.Cell = seed.Cell;
            this.MapId = seed.MapId;
            this.FirstActorSequence = seed.FirstActorSequence;
        }

        public MazeCell Cell { get; }
        public int MapId { get; }
        public bool HellPartyDefeated
        {
            get
            {
                if (this.hellGroups.Count == 0) return false;
                foreach (var group in this.hellGroups.Values)
                    if (!group.IsSettled) return false;
                return true;
            }
        }

        public ushort FirstActorSequence { get; }

        public long Revision
        {
            get => this.revision;
            set { this.revision = value; this.Changed(); }
        }

        public bool ClearOpen
        {
            get => this.clearOpen;
            set { this.clearOpen = value; this.Changed(); }
        }

        /// <summary>Counts every change to what <see cref="Snapshot"/> shows, including those that
        /// leave <see cref="Revision"/> alone.</summary>
        public long Version { get; private set; }

        public void AddDestroyedObjectCodes(ImmutableArray<int>.Builder codes)
        {
            foreach (var state in this.objects)
                if (state.IsConsumed) codes.Add(state.Object.Code);
        }

        public bool IsCleared
        {
            get
            {
                if (this.MechanismBlocksClear) return false;
                foreach (var actor in this.actors.Values)
                    if (actor.BlocksClear && !actor.IsDead) return false;
                return true;
            }
        }

        private void Changed()
        {
            this.snapshot = null;
            this.Version++;
        }
        public bool WillClearAfterDeath(ushort sequence, IReadOnlyList<ushort> suppressed) =>
            !this.MechanismBlocksClear && this.actors.Values.All(actor => !actor.BlocksClear || actor.IsDead
                || actor.Sequence == sequence || suppressed.Contains(actor.Sequence));
        public bool HasLivingBossExcept(ushort sequence) => this.actors.Values.Any(actor =>
            actor.Sequence != sequence && actor.BlocksClear && actor.Actor.IsBoss && !actor.IsDead);

        public DungeonCellObjectState ObjectAt(int index) => this.objects[index];

        public bool HasUnopenedRewardObject(int dungeonId, int objectIndex, ISealedTreasureRuleService rules) =>
            this.objects.Any(x => x.Object.Id.Section == DungeonObjectSection.SpecialPassive
                && x.Object.Id.Index == objectIndex && !x.IsConsumed
                && rules.RequiresDestroyedObject(dungeonId, x.Object.Code));

        public void ConsumeObject(int index)
        {
            this.objects[index] = this.objects[index] with { IsConsumed = true, PendingLoot = [] };
            this.Revision++;
        }

        public void AddActors(IReadOnlyList<DungeonCellActorState> additions)
        {
            foreach (var actor in additions) this.actors.Add(actor.Sequence, actor with { PendingLoot = Sealed(actor.PendingLoot) });
            this.Revision++;
        }

        public DungeonCellActorState? FindActor(ushort sequence) =>
            this.actors.GetValueOrDefault(sequence);

        public DungeonGroundItem? FindGroundItem(ushort number) =>
            this.groundItems.GetValueOrDefault(number);

        public DungeonGroundItem? RemoveGroundItem(ushort number)
        {
            if (!this.groundItems.Remove(number, out var item))
                return null;
            this.Revision++;
            return item;
        }

        public bool CanClaimDeath(ushort sequence) =>
            this.actors.TryGetValue(sequence, out var actor) && !actor.IsDead
                && (actor.RequiredCombatant || actor.Actor.Declaration?.IsDummy != true);

        public IReadOnlyList<DungeonGroundItem>? CommitActorDeath(
            ushort sequence,
            Func<RolledDrop, bool> mayMaterialize, IReadOnlyList<RolledDrop>? resolvedLoot, IReadOnlyList<RolledDrop> bonus,
            out DropMaterializationCount capacity)
        {
            capacity = default;
            if (!this.actors.TryGetValue(sequence, out var actor) || actor.IsDead)
                return null;

            var completedGroup = actor.HellGroupIndex is { } groupId
                && this.hellGroups.TryGetValue(groupId, out var group) && !group.IsSettled
                && group.ActorSequences.All(member => member == sequence || this.actors[member].IsDead)
                    ? group : null;
            var rewards = (resolvedLoot ?? actor.PendingLoot).Concat(completedGroup is not null && actor.EligibleForHellGroupReward
                ? completedGroup.PendingLoot : []).Concat(bonus);
            var selected = this.materialization.SelectDeath(rewards
                .Where(rolled => rolled.Delivery == RolledDropDelivery.Ground)
                .Where(mayMaterialize));
            capacity = selected.Count;
            var added = this.AppendGroundItems(selected.Items.Select(rolled =>
                    new DungeonGroundItemDraft(
                        rolled.ItemId,
                        rolled.Count,
                        rolled.Durability,
                        rolled.Kind == DropItemKind.Equipment,
                        DungeonGroundItemSource.FromActor(sequence),
                        rolled.Rarity,
                        rolled.Kind,
                        rolled.OwnerCharacterId)
                        { RequiresOrdinaryDimensionEntry = rolled.RequiresOrdinaryDimensionEntry }).ToArray());

            this.actors[sequence] = actor with { IsDead = true, PendingLoot = [], LostLandBonus = null };
            if (completedGroup is not null)
                this.hellGroups[completedGroup.GroupIndex] = completedGroup with { IsSettled = true, PendingLoot = [] };
            this.Revision++;
            return added;
        }

        // Part of the final boss death change: no separate ground roll, reward, or revision.
        public IReadOnlyList<ushort> SuppressibleEnemies(Func<ushort, bool> canSuppress) => this.actors.Values
                .Where(actor => actor.BlocksClear && !actor.RequiredCombatant && !actor.Actor.IsBoss
                    && actor.Actor.Declaration?.Source != DungeonActorSpawnSource.SpecialPassiveObject
                    && !actor.IsDead && canSuppress(actor.Sequence))
                .OrderBy(actor => actor.Sequence)
                .Select(actor => actor.Sequence)
                .ToArray();

        public void SuppressEnemies(IReadOnlyList<ushort> sequences)
        {
            foreach (var sequence in sequences)
                this.actors[sequence] = this.actors[sequence] with { IsDead = true, PendingLoot = [], LostLandBonus = null };
            this.Changed();
        }

        public IReadOnlyList<DungeonGroundItem> AppendGroundItems(
            IReadOnlyList<DungeonGroundItemDraft> items)
        {
            if (items.Any(draft => draft.Count <= 0))
                throw new ArgumentOutOfRangeException(nameof(items), "Ground item count must be positive.");
            var (first, granted) = this.allocateGroundItemNumbers(items.Count);

            var added = new List<DungeonGroundItem>(granted);
            for (var index = 0; index < granted; index++)
            {
                var draft = items[index];
                added.Add(new DungeonGroundItem(
                    checked((ushort)(first + index)),
                    draft.ItemId,
                    draft.Count,
                    draft.Durability,
                    draft.IsEquipment,
                    draft.Source,
                    draft.Rarity,
                    draft.Kind,
                    draft.OwnerCharacterId)
                    { RequiresOrdinaryDimensionEntry = draft.RequiresOrdinaryDimensionEntry });
            }

            foreach (var item in added)
                this.groundItems.Add(item.Number, item);
            this.Changed();
            return added;
        }

        /// <remarks>
        /// One snapshot is shared by every view until the room changes, so nothing in it may be
        /// writable: the records are immutable and only ever replaced, every list inside them was
        /// sealed on the way in, and the snapshot's own arrays are handed out read-only.
        /// </remarks>
        public DungeonCellState Snapshot() => this.snapshot ??= this.BuildSnapshot();

        private DungeonCellState BuildSnapshot()
        {
            var actors = new DungeonCellActorState[this.actors.Count];
            this.actors.Values.CopyTo(actors, 0);
            Array.Sort(actors, static (left, right) => left.Sequence.CompareTo(right.Sequence));
            var ground = new DungeonGroundItem[this.groundItems.Count];
            this.groundItems.Values.CopyTo(ground, 0);
            Array.Sort(ground, static (left, right) => left.Number.CompareTo(right.Number));
            var groups = new DungeonCellHellGroupState[this.hellGroups.Count];
            this.hellGroups.Values.CopyTo(groups, 0);
            Array.Sort(groups, static (left, right) => left.GroupIndex.CompareTo(right.GroupIndex));
            return new(this.Cell, this.MapId, this.Revision, this.FirstActorSequence,
                ImmutableCollectionsMarshal.AsImmutableArray(actors),
                ImmutableCollectionsMarshal.AsImmutableArray(ground), this.ClearOpen)
            {
                FatigueBurnedBy = this.fatigueBurnedBy,
                DrawMultipliers = this.drawMultipliers,
                MechanismBlocksClear = this.MechanismBlocksClear,
                Mechanisms = this.Mechanisms,
                Objects = ImmutableArray.Create(this.objects),
                HellGroups = ImmutableCollectionsMarshal.AsImmutableArray(groups),
            };
        }

        // A caller's list may be an array or list it still holds; a sealed copy cannot be cast back
        // and written, which a snapshot shared by every view depends on.
        private static IReadOnlyList<T> Sealed<T>(IReadOnlyList<T> list) =>
            list is ImmutableArray<T> ? list
            : list.Count == 0 ? Array.Empty<T>()
            : ImmutableArray.CreateRange(list);
    }

    private sealed class ParticipantProgress
    {
        public EpicPieceShopOffer? EpicPieceOffer { get; set; }
        public SkillPayment? PendingSkillPayment { get; set; }
        public ImmutableArray<DungeonSecretShopItem> SecretShopItems { get; set; } = [];
        public bool IsSettled { get; set; }
        public ClearRewardCardSet? ClearRewardCards { get; set; }
        public bool CardLayoutOpen { get; set; }
        /// <summary>Set once the character has departed; the progress itself is kept.</summary>
        public bool Released { get; set; }
    }

    private sealed record SkillPayment(SelectedSessionIdentity Session, long RoomVersion, long Ordinal, int Cubes);

    private readonly record struct ParticipantEffectKey(RoomActorId Actor, CharacterId CharacterId);
    private readonly record struct GroundDropClaimKey(GroundDropId Drop, CharacterId CharacterId);
    private readonly record struct ClearRewardCardClaimKey(CharacterId CharacterId, ClearRewardCardId Card);
    private readonly record struct ClearRewardReservation(CharacterId CharacterId, long Token);
}
