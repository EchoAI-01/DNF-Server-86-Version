
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Dfo.Server.Host.Clock;

internal sealed class ClockControl(
    ClockSettings settings, TimeProvider clock, IHostApplicationLifetime lifetime, ILogger<ClockControl> logger)
    : BackgroundService
{
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(3);
    private const int MaxMessageSize = 1024;
    private const int WindowsClientClosed = unchecked((int)0x800700E8); // HRESULT_FROM_WIN32(ERROR_NO_DATA)
    private const PipeOptions LocalOptions = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private NamedPipeServerStream? listener;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (settings.Instance is { } instance)
        {
            var name = ClockSettings.PipeName(instance);
            try
            {
                listener = OperatingSystem.IsWindows() ? CreateWindowsPipe(name)
                    : new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, LocalOptions | PipeOptions.FirstPipeInstance);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Cannot reserve the clock pipe for instance '{instance}'.", error);
            }
        }

        logger.LogInformation("Host clock mode={Mode}, instance={Instance}, scenarioUtc={ScenarioUtc:O}, paused={Paused}, realUtc={RealUtc:O}",
            settings.Instance is null ? "real" : "test", settings.Instance, clock.GetUtcNow(), settings.StartPaused, TimeProvider.System.GetUtcNow());
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (listener is not { } pipe) return;
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        stoppingToken = stopping.Token;
        try
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var started = lifetime.ApplicationStarted.Register(() => ready.TrySetResult());
            await ready.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!await TryAcceptAsync(pipe, stoppingToken).ConfigureAwait(false)) continue;
                try
                {
                    using var exchange = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    exchange.CancelAfter(ExchangeTimeout);
                    var request = await ReadAsync<ClockRequest>(pipe, exchange.Token).ConfigureAwait(false);
                    stoppingToken.ThrowIfCancellationRequested();
                    var reply = Execute((ScenarioTimeProvider)clock, request);
                    await WriteAsync(pipe, reply, exchange.Token).ConfigureAwait(false);
                    // Windows Disconnect can discard unread output. Wait for the client to consume it.
                    await pipe.ReadExactlyAsync(new byte[1], exchange.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or JsonException or InvalidDataException
                    or UnauthorizedAccessException || error is OperationCanceledException && !stoppingToken.IsCancellationRequested)
                {
                    logger.LogDebug(error, "Clock control exchange ended");
                }
                finally
                {
                    pipe.Disconnect();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            pipe.Dispose();
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        listener?.Dispose();
    }

    private async Task<bool> TryAcceptAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        try
        {
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            return true;
        }
        catch (UnauthorizedAccessException error)
        {
            logger.LogDebug(error, "Clock control rejected a different user");
            return false;
        }
        catch (IOException error) when (OperatingSystem.IsWindows() && error.HResult == WindowsClientClosed)
        {
            // A client can leave before ConnectNamedPipe. The native instance needs a disconnect,
            // but NamedPipeServerStream has not entered its connected state yet.
            if (!DisconnectNamedPipe(pipe.SafePipeHandle))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DisconnectNamedPipe(SafePipeHandle pipe);

    [SupportedOSPlatform("windows")]
    private static NamedPipeServerStream CreateWindowsPipe(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Clock control requires a Windows user SID.");
        var security = new PipeSecurity();
        security.SetOwner(user);
        // SMB can present the same user SID. Deny the network logon group explicitly.
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    public static async Task<int> RunCliAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length is < 4 or > 5 || args[1] != "--instance" || !ClockSettings.IsValidInstance(args[2]))
            return await PrintAsync(output, error, new(Error: "invalid_command",
                Detail: "Usage: clock --instance <id> now|pause|resume|set <ISO timestamp>|advance <duration>"));

        ClockReply reply;
        using var timeout = new CancellationTokenSource(ExchangeTimeout);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", ClockSettings.PipeName(args[2]), PipeDirection.InOut, LocalOptions);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            await WriteAsync(pipe, new ClockRequest(args[3], args.Length == 5 ? args[4] : null), timeout.Token).ConfigureAwait(false);
            reply = await ReadAsync<ClockReply>(pipe, timeout.Token).ConfigureAwait(false);
            await pipe.WriteAsync(new byte[1], timeout.Token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or OperationCanceledException
            or JsonException or InvalidDataException)
        {
            reply = new(Error: "unavailable", Detail: "No response from the specified local test Host.");
        }

        return await PrintAsync(output, error, reply).ConfigureAwait(false);
    }

    private static async Task<int> PrintAsync(TextWriter output, TextWriter error, ClockReply reply)
    {
        await (reply.Error is null ? output : error).WriteLineAsync(JsonSerializer.Serialize(reply, Json)).ConfigureAwait(false);
        return reply.Error switch { null => 0, "unavailable" => 3, _ => 2 };
    }

    private static ClockReply Execute(ScenarioTimeProvider clock, ClockRequest request)
    {
        try
        {
            var result = request switch
            {
                { Operation: "now", Value: null } => clock.Read(),
                { Operation: "pause", Value: null } => clock.SetPaused(true),
                { Operation: "resume", Value: null } => clock.SetPaused(false),
                { Operation: "set", Value: { } value } when ClockSettings.TryParseInstant(value, out var utc) => clock.Set(utc),
                { Operation: "advance", Value: { } value } when ClockSettings.TryParseDuration(value, out var delta) => clock.Advance(delta),
                _ => null,
            };
            return result is null ? new(Error: "invalid_command",
                Detail: "Use now, pause, resume, set with an explicit offset, or advance with a nonnegative duration in ms/s/m/h/d.")
                : new(result.UtcNow, result.Paused);
        }
        catch (ArgumentOutOfRangeException failure)
        {
            return new(Error: "invalid_time_change", Detail: failure.Message);
        }
    }

    private static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct)
    {
        var prefix = new byte[sizeof(ushort)];
        await stream.ReadExactlyAsync(prefix, ct).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadUInt16LittleEndian(prefix);
        if (size is 0 or > MaxMessageSize) throw new InvalidDataException("Invalid clock message size.");
        var payload = new byte[size];
        await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload, Json) ?? throw new JsonException("Missing clock message.");
    }

    private static async Task WriteAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (payload.Length > MaxMessageSize) throw new InvalidDataException("Clock message exceeds its size limit.");
        var prefix = new byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(prefix, (ushort)payload.Length);
        await stream.WriteAsync(prefix, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
    }

    private sealed record ClockRequest(string Operation, string? Value);
    private sealed record ClockReply(DateTimeOffset? UtcNow = null, bool? Paused = null, string? Error = null, string? Detail = null);
}
