namespace Dfo.Server.Application.Execution;

/// <summary>
/// Continue a committed dungeon departure in the reserved town mailbox. Keep the caller's
/// command scope and outbox alive. No transaction, second command or user callback is posted.
/// </summary>
public sealed class TownHandoff
{
    private readonly TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<OwnershipChanges> request = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<OwnershipChanges> Requested => request.Task;
    internal Task? Body { get; set; }
    internal int Destination { get; }
    private readonly GameplayOwner from;

    internal TownHandoff(GameplayOwner from, int destination) =>
        (this.from, Destination) = (from, destination);

    public static ValueTask SwitchAsync()
    {
        var changes = OwnershipChanges.Current;
        if (changes?.Handoff is not { } handoff || !changes.Returning(handoff.from))
            return ValueTask.CompletedTask;
        changes.Take();
        handoff.request.SetResult(changes);
        return new(handoff.resume.Task);
    }

    internal void Fail(Exception error) => resume.TrySetException(error);

    internal void Resume(OwnershipChanges changes)
    {
        changes.Worker = Destination;
        changes.Handoff = null;
        resume.SetResult();
    }
}
