using System.Collections.Immutable;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Execution;

internal enum SceneKind { Town, Dungeon, IllusionTower, BossTower, Duel }
internal readonly record struct GameplayScene(SceneKind Kind, Guid Instance);

internal sealed record GameplayOwner(SelectedSessionIdentity Session, GameplayScene Scene, long Generation,
    long Previous = 0, bool Advanced = false);

/// <summary>
/// Only one writer can publish a transition. Frozen tickets outside the departing party stay valid.
/// A producer capturing a ticket sees a complete party before or after acceptance, never a partial roster.
/// </summary>
internal sealed class GameplayOwnership
{
    internal sealed record Snapshot(
        ImmutableDictionary<NetworkConnectionId, GameplayOwner> Connections,
        ImmutableDictionary<CharacterId, NetworkConnectionId> Characters,
        ImmutableDictionary<int, int> Channels,
        long Generation);

    internal Snapshot Current => Volatile.Read(ref current);
    private Snapshot current = new(ImmutableDictionary<NetworkConnectionId, GameplayOwner>.Empty,
        ImmutableDictionary<CharacterId, NetworkConnectionId>.Empty, ImmutableDictionary<int, int>.Empty, 0);
    private OwnershipChanges? frozen;

    internal GameplayOwner? Capture(NetworkConnectionId id) => Volatile.Read(ref current).Connections.GetValueOrDefault(id);

    internal bool IsCurrent(GameplayOwner ticket) => Volatile.Read(ref frozen)?.Revokes(ticket) != true
        && Capture(ticket.Session.ConnectionId)?.Generation == ticket.Generation;

    internal int ChannelOf(int port) => Volatile.Read(ref current).Channels.GetValueOrDefault(port, port);

    internal OwnershipChanges Begin(bool exclusive, bool stale = false) =>
        new(this, Volatile.Read(ref current), exclusive) { StaleInput = stale };

    internal void Take(OwnershipChanges transfer, Snapshot before)
    {
        if (!ReferenceEquals(before, current) || Interlocked.CompareExchange(ref frozen, transfer, null) is not null)
            throw new InvalidOperationException("The ownership snapshot has already been handed off.");
    }

    internal void Accept(OwnershipChanges transfer, Snapshot after)
    {
        if (!ReferenceEquals(frozen, transfer))
            throw new InvalidOperationException("Only an outstanding transfer can be accepted.");
        Volatile.Write(ref current, after);
        Volatile.Write(ref frozen, null);
    }
}

/// <summary>
/// Bindings report actual session changes. Transaction participants report only committed changes.
/// The job publishes once before its outbox. A committed return can freeze its departing
/// tickets until the town continuation finishes. Even a failed projection publishes the exit.
/// </summary>
internal sealed class OwnershipChanges(GameplayOwnership directory, GameplayOwnership.Snapshot initial, bool exclusive)
{
    private static readonly GameplayJobSlot<OwnershipChanges> Slot = new();
    internal static OwnershipChanges? Current => Slot.Current;
    internal void Attach() => Slot.GetOrCreate("Starting gameplay routing", () => this);

    private GameplayOwnership.Snapshot before = initial;
    internal SelectionPreparation? Preparation { get; set; }

    // The departure and channel mapping have already been published. Do not restore
    // their old directory over another selection's binding when the reader returns.
    internal void PauseSelection() => finished = true;

    internal void ResumeSelection()
    {
        before = next = directory.Current;
        finished = false;
        Preparation = null;
    }
    private GameplayOwnership.Snapshot next = initial;
    private bool finished;
    private Exception? violation;
    internal bool StaleInput { get; init; }
    internal int Worker { get; set; }
    internal TownHandoff? Handoff { get; set; }
    internal bool Revokes(GameplayOwner ticket) =>
        next.Connections.GetValueOrDefault(ticket.Session.ConnectionId)?.Generation != ticket.Generation;
    internal bool Returning(GameplayOwner from) =>
        next.Connections.GetValueOrDefault(from.Session.ConnectionId) is { Scene.Kind: SceneKind.Town } target
        && from.Session == target.Session && target.Previous == from.Generation;

    internal long Transfers => next.Generation - before.Generation;

    private void DemandExclusive()
    {
        if (!exclusive || finished)
            throw violation ??= new InvalidOperationException("An ownership transition requires an exclusive gameplay job.");
    }

    internal void Channel(int port, int channel)
    {
        if (next.Channels.TryGetValue(port, out var known) && known == channel) return;
        DemandExclusive();
        next = next with { Channels = next.Channels.SetItem(port, channel) };
    }

    internal void Bind(SelectedSessionIdentity session)
    {
        DemandExclusive();
        if (next.Connections.TryGetValue(session.ConnectionId, out var previous)) Release(previous.Session);
        if (next.Characters.TryGetValue(session.CharacterId, out var existing)) Release(next.Connections[existing].Session);
        var generation = checked(next.Generation + 1);
        next = next with
        {
            Characters = next.Characters.Add(session.CharacterId, session.ConnectionId),
            Connections = next.Connections.Add(session.ConnectionId, new(session, default, generation)),
            Generation = generation
        };
    }

    internal void Release(SelectedSessionIdentity session)
    {
        DemandExclusive();
        if (next.Connections.GetValueOrDefault(session.ConnectionId)?.Session != session) return;
        next = next with
        {
            Characters = next.Characters.Remove(session.CharacterId),
            Connections = next.Connections.Remove(session.ConnectionId),
            Generation = checked(next.Generation + 1)
        };
    }

    internal void Dungeon(CharacterId character, DungeonParticipationOwner? target) =>
        Move(character, target is null ? default : new(target.Mode switch
        {
            DungeonParticipationMode.Ordinary => SceneKind.Dungeon,
            DungeonParticipationMode.BossTower => SceneKind.BossTower,
            DungeonParticipationMode.IllusionTower => SceneKind.IllusionTower,
            _ => throw new InvalidOperationException("Unmapped dungeon mode.")
        }, target.RunId), duel: false);

    internal void Duel(CharacterId character, Guid? room) =>
        Move(character, room is { } id ? new(SceneKind.Duel, id) : default, duel: true);

    private void Move(CharacterId character, GameplayScene scene, bool duel)
    {
        DemandExclusive();
        if (!next.Characters.TryGetValue(character, out var id)) return;
        var prior = next.Connections[id];
        if (prior.Scene == scene) return;
        if (scene.Kind == SceneKind.Town && (prior.Scene.Kind == SceneKind.Duel) != duel) return;
        var generation = checked(next.Generation + 1);
        next = next with
        {
            Connections = next.Connections.SetItem(id, new(prior.Session, scene, generation, prior.Generation)),
            Generation = generation
        };
    }

    // The first load can run guild and entry transactions. Only ordinary subsequent loads are local.
    internal void Advanced(CharacterId character, Guid run)
    {
        // Repeated moves within an ordinary run do not change its routing or loading eligibility.
        if (!next.Characters.TryGetValue(character, out var id) || next.Connections[id] is not { Advanced: false } owner
            || owner.Scene != new GameplayScene(SceneKind.Dungeon, run)) return;
        DemandExclusive();
        next = next with { Connections = next.Connections.SetItem(id, owner with { Advanced = true }) };
    }

    internal void Take()
    {
        DemandExclusive();
        directory.Take(this, before);
        finished = true;
    }

    internal void Accept() => directory.Accept(this, next);

    internal void Publish()
    {
        // An unexpected membership mutation can already have changed a shared index. Stop admission
        // even if a handler swallowed the guard exception rather than run with a stale directory.
        if (violation is not null) throw violation;
        if (ReferenceEquals(before, next)) return;
        if (!finished) Take();
        Accept();
    }
}
