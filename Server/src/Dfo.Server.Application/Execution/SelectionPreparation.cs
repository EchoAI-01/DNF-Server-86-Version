using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Execution;

// The input reader alone owns the bounded list of unfinished selections.
// Ready jobs register their active interval before entering a lane. A returning
// reader closes admission behind itself and waits only for already admitted turns.
// No lane is held while joining either side of this barrier.
internal sealed class SelectionGroup
{
    private readonly Dictionary<NetworkConnectionId, Task> readers = [];
    private readonly List<Task> active = [];
    private Task publication = Task.CompletedTask;

    internal bool CanAdd(NetworkConnectionId connection) => readers.Count < 4 && !readers.ContainsKey(connection);
    internal void Add(NetworkConnectionId connection, Task end) => readers.Add(connection, end);
    internal Task Drain() => Task.WhenAll(readers.Values);

    internal Task Admit(Task until)
    {
        lock (active)
        {
            active.RemoveAll(static task => task.IsCompleted);
            active.Add(until);
            return publication;
        }
    }

    internal Task Resume(Task until)
    {
        lock (active)
        {
            var prior = Task.WhenAll(active.Append(publication));
            active.Clear();
            publication = until;
            return prior;
        }
    }
}

/// <summary>One read-only interval between committed entry corrections and world publication.</summary>
public sealed class SelectionPreparation
{
    private readonly SelectionGroup group;
    private readonly TaskCompletionSource opened;
    private readonly Task end;
    private readonly Action release;
    private readonly Func<Task> acquire;
    private readonly Action<OwnershipChanges> publish;
    private readonly IBufferedPersistence buffer;

    internal SelectionPreparation(SelectionGroup group, TaskCompletionSource opened, Task end,
        Action release, Func<Task> acquire, Action<OwnershipChanges> publish, IBufferedPersistence buffer)
    {
        this.group = group;
        this.opened = opened;
        this.end = end;
        this.release = release;
        this.acquire = acquire;
        this.publish = publish;
        this.buffer = buffer;
    }

    public static SelectionPreparation? Current => OwnershipChanges.Current?.Preparation;

    public async ValueTask<T> ReadAsync<T>(SelectedSessionIdentity session, Func<ValueTask<T>> read)
    {
        if (OwnershipChanges.Current is not { } changes || changes.Preparation != this || opened.Task.IsCompleted)
            throw new InvalidOperationException("Selection preparation must run once in its original command.");
        DemandFlushed(session);
        publish(changes);
        changes.PauseSelection();
        release();
        opened.SetResult();
        try
        {
            // SQLite reads may complete synchronously. Yield the lane consumer as well as its turn.
            await Task.Yield();
            return await read().ConfigureAwait(false);
        }
        finally
        {
            await group.Resume(end).ConfigureAwait(false);
            await acquire().ConfigureAwait(false);
            changes.ResumeSelection();
            DemandFlushed(session);
        }
    }

    private void DemandFlushed(SelectedSessionIdentity session)
    {
        if (buffer.HasPending(session.CharacterId))
            throw new InvalidOperationException("Selection snapshot would cross an unflushed room write.");
    }
}
