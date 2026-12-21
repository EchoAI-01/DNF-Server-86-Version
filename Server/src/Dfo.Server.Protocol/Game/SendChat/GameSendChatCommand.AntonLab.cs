#if ANTON_RAID_LAB
using Dfo.Server.Data.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.SendChat;

internal sealed partial class GameSendChatCommandHandler
{
    private static readonly HashSet<long> LabAccounts = (Environment.GetEnvironmentVariable("ANTON_LAB_ACCOUNTS") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).Where(id => id > 0).ToHashSet();

    private async ValueTask<bool> ClearRaidAsync(CommandExecutionContext execution, SelectedSessionIdentity speaker,
        NetworkDispatchContext dispatch, SendChatRequest request, CancellationToken ct)
    {
        execution.Request!.DemandCurrent();
        if (labRuns.Find(speaker.CharacterId) is not { Layout.Mode: DungeonRunMode.AntonRaid mode,
                ClearOpen: false, IsSettled: false } run)
        {
            logger.LogInformation("AntonLab clear ignored character={Character} reason=NoOpenRaidRun", speaker.CharacterId);
            return false;
        }
        var members = labRecipients.Find(speaker, run.RunId);
        if (!members.Contains(speaker) || members.Any(member => !LabAccounts.Contains(member.AccountId.Value)))
        {
            logger.LogInformation("AntonLab clear ignored run={Run} reason=IneligibleParty", run.RunId);
            return false;
        }
        var recipient = new SelectedSessionRecipient(speaker, dispatch.Connection, request.Metadata);
        var accepted = await units.WriteAsync(execution, new("AntonLabClear", [recipient]),
            (_, token) => raids.TryLabClearAsync(run, members, token), ct).ConfigureAwait(false);
        if (!accepted)
        {
            logger.LogInformation("AntonLab clear ignored run={Run} reason=NotReadyOrClosed", run.RunId);
            return false;
        }

        // Match monster death ordering. Commit the raid transition before deciding whether
        // the run receives a normal clear or the whole raid is already settling.
        var settling = raids.SettlementOf(speaker) is not null;
        var clear = labRuns.TryOpenClear(speaker.CharacterId, run.RunId, run.RoomVersion);
        var delivered = clear is null ? 0 : await DungeonClearCommandProjection.DeliverAsync(
            sessions, labRuns, members, labQuests, outbox, speaker, clear, ct, settling).ConfigureAwait(false);
        logger.LogInformation("AntonLab clear character={Character} raid={Identity} run={Run} dungeon={Dungeon} members={Members} settling={Settling} opened={Opened} delivered={Delivered}",
            speaker.CharacterId, mode.Identity, run.RunId, run.Layout.DungeonId, members.Count, settling, clear is not null, delivered);
        return true;
    }
}
#endif
