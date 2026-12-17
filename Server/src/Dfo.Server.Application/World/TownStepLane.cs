using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Authentication;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

/// <summary>
/// The in-area town step, off the executor (runtime spec, "城镇区内移动车道"). It reads the session, the
/// connection's fence and the entry readiness, moves the character through the online runtime (the only writer of
/// positions) and hands the echo and the step straight to the sender; there is no job, transaction or job outbox.
/// </summary>
/// <remarks>
/// The step is encoded once and shared by every recipient of the endpoint, unless the encoder logs each frame
/// against its connection. Recipients are the area's members sharing town presence whose own arrival has been
/// sent; their sessions are not re-checked one by one, so a recipient whose connection is closing may still get
/// the frame, which its queue then drops or delivers harmlessly ahead of the close.
/// </remarks>
internal sealed class TownStepLane : ITownStepLane
{
    private readonly ISelectedSessionDomainService sessions;
    private readonly OnlineCharacterRuntimeDomainService runtime;
    private readonly SelectedSessionSafety safety;
    private readonly LoginSessionRegistry logins;
    private readonly INetworkConnectionContexts? contexts;
    private readonly IOutboundMessageEncoder? encoder;
    private readonly IOutboundSender? sender;

    /// <summary>Without networking every connection is unknown, so every step goes to its command.</summary>
    public TownStepLane(ISelectedSessionDomainService sessions, OnlineCharacterRuntimeDomainService runtime,
        SelectedSessionSafety safety, LoginSessionRegistry logins)
    {
        this.sessions = sessions;
        this.runtime = runtime;
        this.safety = safety;
        this.logins = logins;
    }

    public TownStepLane(ISelectedSessionDomainService sessions, OnlineCharacterRuntimeDomainService runtime,
        SelectedSessionSafety safety, LoginSessionRegistry logins, INetworkConnectionContexts contexts,
        IOutboundMessageEncoder encoder, IOutboundSender sender)
        : this(sessions, runtime, safety, logins)
    {
        this.contexts = contexts;
        this.encoder = encoder;
        this.sender = sender;
    }

    public TownStepOutcome TryStep<TState>(NetworkConnectionContext connection, short x, short y, byte direction,
        TState state, Func<ushort, TState, IServerNetworkMessage> compose)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(compose);
        // Without a network, or on the wrong endpoint, the command decides what happens, as it always has.
        if (contexts is null || encoder is null || sender is null || connection.EndpointKind != NetworkEndpointKind.Game)
            return TownStepOutcome.Executor;
        if (safety.IsBlocked(connection) || logins.IsSuperseded(connection.ConnectionId))
            return TownStepOutcome.Ignored;
        if (sessions.FindByConnection(connection.ConnectionId) is not { } session || !sessions.IsInWorld(session))
            return TownStepOutcome.Ignored;
        // The first report settles the entry (and may send the growth capsule), which reads storage.
        if (!runtime.HasConfirmedInitialTownPosition(session))
            return TownStepOutcome.Executor;

        var message = compose(session.WireUserId, state);
        var echo = OutboundEntry.Batch(connection, [message], encoder.EncodeMessage(connection, message));
        var step = runtime.StepFromLane(session, x, y, direction, (Lane: this, Echo: echo),
            static (send, _, peers) => send.Lane.Submit(send.Echo, peers));
        return step switch
        {
            TownLaneStep.Moved => TownStepOutcome.Sent,
            TownLaneStep.Arriving => TownStepOutcome.Executor,
            _ => TownStepOutcome.Ignored,
        };
    }

    // Runs under the location lock: lookups, a shared entry per recipient and one submission.
    private void Submit(OutboundEntry echo, ReadOnlySpan<SelectedSessionIdentity> peers)
    {
        var entries = new OutboundEntry[peers.Length + 1];
        entries[0] = echo;
        var count = 1;
        var shared = !encoder!.LogsEachFrame;
        foreach (var peer in peers)
        {
            if (!contexts!.TryGet(peer.ConnectionId, out var target) || target is null
                || target.EndpointKind != echo.Connection.EndpointKind)
                continue;
            entries[count++] = shared
                ? echo.SharedWith(target, OutboundDelivery.BestEffort)
                : OutboundEntry.Batch(target, echo.Messages, encoder.EncodeMessage(target, echo.Messages[0]),
                    OutboundDelivery.BestEffort);
        }

        sender!.Submit(count == entries.Length ? entries : entries[..count]);
    }
}
