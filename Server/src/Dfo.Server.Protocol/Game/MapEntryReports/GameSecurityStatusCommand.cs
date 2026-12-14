using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.MapEntryReports;

public sealed record GameSecurityStatusCommand(NetworkDispatchContext Dispatch, SecurityStatusReport Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameSecurityStatusCommandHandler(
    IGameCommandOutbox sender,
    ITelemetryCollector telemetry,
    ILogger<SecurityStatusHandler> logger) : ICommandHandler<GameSecurityStatusCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext execution,
        GameSecurityStatusCommand command, CancellationToken cancellationToken)
    {
        var context = command.Dispatch;
        var message = command.Input;
        telemetry.TryRecord(
            ClientMessageType.GameSecurityStatus,
            TelemetryCategory.Security,
            message.Body,
            context.Connection,
            message.Metadata.Sequence,
            sourceTag: "protocol:security-status");
        logger.LogInformation(
            "Security status {ConnectionId}: {Body}",
            context.Connection.ConnectionId,
            Convert.ToHexString(message.Body));
        await sender.RegisterCmdAsync(
            context.Connection.ConnectionId,
            new SecurityStatusAcknowledgement(),
            cancellationToken).ConfigureAwait(false);
        return true;
    }
}
