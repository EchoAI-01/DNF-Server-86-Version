using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Abstractions.World;

/// <summary>What the town step lane did with a reported position.</summary>
public enum TownStepOutcome
{
    /// <summary>The character moved; the echo and the step to its area are with the sender.</summary>
    Sent,

    /// <summary>Nothing to do: no character of this connection stands in town, or the connection is going away.</summary>
    Ignored,

    /// <summary>Not the lane's to take; the caller hands the report to its command on the executor.</summary>
    Executor,
}

/// <summary>
/// A step inside the town area the character already stands in, taken off the gameplay executor: it moves the
/// character and sends the echo and the step to the area, without a job, a transaction or the job outbox.
/// </summary>
/// <remarks>
/// It takes only a step that needs nothing else. The first report of a session (which also settles the entry)
/// and a step of a character whose own arrival is still being sent go to the executor, as does everything when
/// there is no network to send on.
/// </remarks>
public interface ITownStepLane : IOffExecutorLane
{
    /// <param name="compose">The position message, from the mover's wire user id and <paramref name="state"/>.</param>
    TownStepOutcome TryStep<TState>(NetworkConnectionContext connection, short x, short y, byte direction,
        TState state, Func<ushort, TState, IServerNetworkMessage> compose);
}
