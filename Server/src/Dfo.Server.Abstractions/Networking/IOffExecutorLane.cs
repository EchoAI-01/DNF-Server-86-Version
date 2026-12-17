namespace Dfo.Server.Abstractions.Networking;

/// <summary>
/// A service a protocol message handler may call before its command: it runs in the receive callback, off the
/// gameplay executor, and hands the message to the command only when it cannot finish it there.
/// </summary>
/// <remarks>
/// Each lane is a deliberate exception to the single executor. The runtime spec lists every lane with the state
/// it touches and the order it keeps; the handler registry refuses any other injection into a protocol handler.
/// </remarks>
public interface IOffExecutorLane;
