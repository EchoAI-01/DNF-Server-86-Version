using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Scheduling;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Sessions.Lifecycle;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Scheduling;
using Dfo.Server.Application.Sessions.Lifecycle;
using Dfo.Server.Data.Characters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Transactions;

internal static class BufferedPersistenceRegistration
{
    internal static void Add(IServiceCollection services, bool enabled, bool rooms = false)
    {
        services.AddSessionDepartureParticipant<BufferedDeparture>();
        if (!enabled && !rooms) return;
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommandWriteObserver, BufferedWriteObserver>());
        if (rooms)
        {
            services.AddHostedService<RoomWriteWorker>();
            return;
        }
        services.AddScoped<FlushBufferedWritesTask>();
        services.AddScheduledTask(new("persistence.flush", new IntervalTaskSchedule(TimeSpan.FromSeconds(1)),
            typeof(FlushBufferedWritesTask)));
    }
}

// Only immutable committed batches cross this boundary. This worker never runs gameplay.
internal sealed class RoomWriteWorker(IRoomWriteBuffer store, TimeProvider clock, ILogger<RoomWriteWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var ticks = new PeriodicTimer(TimeSpan.FromMilliseconds(250), clock);
        while (await ticks.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try { await store.FlushRoomsAsync(stoppingToken).ConfigureAwait(false); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Room persistence flush failed. Retaining the batch for retry");
                await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken).ConfigureAwait(false);
            }
        }
    }
}

internal sealed class BufferedWriteObserver(IBufferedPersistence store, ISelectedSessionDomainService sessions)
    : ICommandWriteObserver
{
    public ValueTask RegisterAsync(IDomainTransaction transaction, CommandRequestContext request,
        CommandWorkUnitDeclaration declaration, CancellationToken ct)
    {
        var dispatch = request switch
        {
            CommandRequestContext.ProtocolNonEffect plain => plain.Dispatch,
            CommandRequestContext.ProtocolEffectSelected effect => effect.Dispatch,
            CommandRequestContext.ProtocolEffectRejected rejected => rejected.Dispatch,
            _ => null,
        };
        HashSet<CharacterId> owners = [];
        if (dispatch is not null && sessions.FindByConnection(dispatch.Connection.ConnectionId) is { } actor)
            owners.Add(actor.CharacterId);
        foreach (var participant in declaration.Participants) owners.Add(participant.Session.CharacterId);
        if (declaration.FootprintOwners is { } participants)
            foreach (var participant in participants) owners.Add(participant.CharacterId);
        return store.BeginAsync(declaration.WriteIntent, owners, ct);
    }
}

internal sealed class BufferedDeparture(IEnumerable<IBufferedPersistence> buffers) : ISessionDepartureParticipant, ISessionDepartureAction
{
    private readonly IBufferedPersistence? store = buffers.SingleOrDefault();

    public SessionDepartureSlot Slot => SessionDepartureSlots.PositionPersistence;

    public ValueTask<ISessionDepartureAction?> CaptureAsync(SessionDepartureCapture capture, CancellationToken ct) =>
        ValueTask.FromResult<ISessionDepartureAction?>(store?.HasPending(capture.Session.CharacterId) == true ? this : null);

    public ValueTask DepartAsync(ISessionDepartureContext context, CancellationToken ct) =>
        store!.BeginAsync(WriteIntent.Durable, [context.Session.CharacterId], ct);
}

internal sealed class FlushBufferedWritesTask(IBufferedPersistence store, ICommandWorkUnits units) : IScheduledGameplayTask
{
    public async ValueTask<ScheduledTaskBusinessResult> RunAsync(CommandExecutionContext execution,
        ScheduledTaskContext scheduled, CancellationToken ct)
    {
        await units.WriteAsync(execution, new("persistence.flush", []), async (_, token) =>
        {
            await store.FlushDueAsync(token).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
        return ScheduledTaskBusinessResult.Success;
    }
}
