using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game;

namespace Dfo.Server.Protocol.Game.Dungeons;

/// <summary>
/// NOTI 0x022F: where a boss room entrance condition placed its targets, for the minimap.
/// </summary>
/// <remarks>
/// A21 handler 0x0114C580 reads <c>u16 n</c> and <c>n x (u8 x, u8 y, u32 code)</c>, matches each
/// code against the dungeon's <c>[with monster]</c> icon entries and gives the matching icon this
/// room. Sent after DUNGEON_INFO and before START_MAP, as the reference server sends it. A dungeon
/// whose icons are fixed <c>[grid]</c> cells (2016) matches nothing and keeps its fixed icons.
/// </remarks>
internal sealed record DungeonEntranceTargetIconsNotification(IReadOnlyList<DungeonEntranceTarget> Targets)
    : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameEntranceTargetIcons;
}

/// <summary>
/// NOTI 0x0138: every target of the boss room entrance condition is hunted.
/// </summary>
/// <remarks>
/// A21 handler 0x01193290 reads <c>u32, u8</c>, discards both, sets <c>dungeon+0xA5C = 1</c>
/// (0x0131C5A0, which Gent Infiltrate's 39718 reads at 0x00BD0190 to clear the 10274 barricades),
/// and for <c>[summon monster]</c> dungeons makes the party leader request CMD 0x0211.
/// </remarks>
internal sealed record DungeonEntranceConditionPassedNotification : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameEntranceConditionPassed;
}

/// <summary>
/// S2C CMD 0x026B <c>TIMER_MODIFY_INFO</c>: timed boss-room entrance status (Gent Infiltrate 2005/8001).
/// </summary>
/// <remarks>
/// A21 handler RVA 0x00D07110 reads the common <c>u8 ok</c> envelope, then two <c>u8</c> bytes
/// formatted in debug logs as <c>타이머: 조건%d 시간%d</c> (condition met, time expired).
/// <list type="bullet">
/// <item><c>01 00 00</c>: timer started / active; keeps local countdown intact and sets <c>sceneCtx+4 = 0</c>.</item>
/// <item><c>01 01 00</c>: 4 towers cleared within 300s; sets <c>sceneCtx+4 = 1</c> and clears the countdown UI,
/// enabling 39718 (17060/36285) to drop PO 19005 (G0_DropShip) → 69200.</item>
/// <item><c>01 00 01</c>: 300s expired; clears the countdown UI and sets <c>sceneCtx+4 = 0</c>.</item>
/// </list>
/// </remarks>
internal sealed record TimerModifyInfoResponse(bool ConditionMet, bool TimedOut) : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameTimerModifyInfoResult;
}

internal static class DungeonEntranceProjection
{
    /// <summary>The icon frame for a run that placed entrance targets; null otherwise.</summary>
    public static DungeonEntranceTargetIconsNotification? IconsFor(DungeonLayout layout) =>
        layout.EntrancePlan is { Targets.Count: > 0 } plan ? new(plan.Targets) : null;
}

internal sealed class DungeonEntranceTargetIconsEncoder : GameNotiMessageEncoder<DungeonEntranceTargetIconsNotification>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(DungeonEntranceTargetIconsNotification message)
    {
        using var stream = new MemoryStream(2 + message.Targets.Count * 6);
        using var writer = new BinaryWriter(stream);
        writer.Write(checked((ushort)message.Targets.Count));
        foreach (var target in message.Targets)
        {
            writer.Write(target.Cell.X);
            writer.Write(target.Cell.Y);
            writer.Write(target.Code);
        }
        return OnePayload(message, stream.ToArray());
    }
}

internal sealed class DungeonEntranceConditionPassedEncoder : GameNotiMessageEncoder<DungeonEntranceConditionPassedNotification>
{
    /// <summary><c>u32 0, u8 0</c>, as the reference builds it; the A21 handler reads and discards both.</summary>
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(DungeonEntranceConditionPassedNotification message) =>
        OnePayload(message, new byte[5]);
}

internal sealed class TimerModifyInfoEncoder : GameCmdMessageEncoder<TimerModifyInfoResponse>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(TimerModifyInfoResponse message) =>
        OnePayload(message, GameCmdEnvelope.Accept([
            (byte)(message.ConditionMet ? 1 : 0),
            (byte)(message.TimedOut ? 1 : 0),
        ]));
}
