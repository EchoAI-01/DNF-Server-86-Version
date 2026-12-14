using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Protocol.Game.CharacterBuffs;

internal sealed record AutoUseSpecialBuff(int ItemId) : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameAutoUseSpecialBuff;
}

internal sealed class AutoUseSpecialBuffEncoder : GameNotiMessageEncoder<AutoUseSpecialBuff>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(AutoUseSpecialBuff message)
    {
        var body = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(body, checked((uint)message.ItemId));
        return OnePayload(message, body);
    }
}

// The only effect is a session-bound outbox entry. A21 reads the duration and modifiers from its template.
internal sealed class AutoUseSpecialBuffHandler(IAutoUseSpecialBuffEligibility eligibility, IGameCommandOutbox outbox) : IEffectHandler
{
    public Type EffectType => typeof(GrantAutoUseSpecialBuffEffect);

    public async ValueTask ValidateAsync(EffectExecutionContext context, DomainEffect effect, CancellationToken ct)
    {
        var itemId = ((GrantAutoUseSpecialBuffEffect)effect).ItemId;
        if (context.Session is null || !await eligibility.AllowsAsync(itemId, ct).ConfigureAwait(false))
            throw new InvalidOperationException($"Auto-use buff requires a selected character and a valid special buff template ({itemId}).");
    }

    public async ValueTask<EffectChange> ApplyAsync(EffectExecutionContext context, DomainEffect effect, CancellationToken ct)
    {
        var itemId = ((GrantAutoUseSpecialBuffEffect)effect).ItemId;
        var session = context.Session ?? throw new InvalidOperationException("Auto-use buff requires a selected character.");
        context.Footprint.DemandEffects(context.Owner);
        if (!await outbox.RegisterSessionNotiWithOutcomeAsync(session, new AutoUseSpecialBuff(itemId), ct).ConfigureAwait(false))
            throw new InvalidOperationException("Auto-use buff recipient is no longer connected.");
        return new AutoUseSpecialBuffQueued(itemId);
    }
}

internal static class AutoUseSpecialBuffRegistration
{
    internal static void AddAutoUseSpecialBuff(this IServiceCollection services)
    {
        services.AddGameNotiMessageEncoder<AutoUseSpecialBuff, AutoUseSpecialBuffEncoder>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEffectHandler, AutoUseSpecialBuffHandler>());
    }
}
