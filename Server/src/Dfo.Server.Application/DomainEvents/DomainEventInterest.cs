using System.Collections.Immutable;
using Dfo.Server.Abstractions.DomainEvents;

namespace Dfo.Server.Application.DomainEvents;

/// <summary>Share one key per event field. The selector reads only the published fact, once per publication.</summary>
public sealed class DomainEventKey<TEvent, TKey> where TEvent : class, IDomainEvent where TKey : notnull
{
    private readonly Func<object, object> read;

    public DomainEventKey(Func<TEvent, TKey> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        read = payload => selector((TEvent)payload);
    }

    public DomainEventInterest<TEvent> In(params TKey[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Length == 0 || keys.Any(key => key is null))
            throw new ArgumentException("An interest needs at least one key and cannot contain null.", nameof(keys));
        return new(new(read, keys.Distinct().Cast<object>().ToImmutableArray()));
    }
}

public sealed class DomainEventInterest<TEvent> where TEvent : class, IDomainEvent
{
    internal DomainEventInterest(IndexedInterest index) => Index = index;
    internal IndexedInterest Index { get; }
}

internal sealed record IndexedInterest(Func<object, object> Read, ImmutableArray<object> Keys);

/// <summary>Indexes apply only when recording new deliveries. Retries always use their stored subscriber ID.</summary>
internal sealed class DomainEventRoutes
{
    private readonly DomainSubscriberRegistration[] all;
    private readonly Field[] fields;

    private sealed record Field(Func<object, object> Read, Dictionary<object, DomainSubscriberRegistration[]> ByValue);

    public DomainEventRoutes(IEnumerable<DomainSubscriberRegistration> registrations)
    {
        all = registrations.Where(r => r.Interest is null).ToArray();
        fields = registrations.Where(r => r.Interest is not null)
            .GroupBy(r => r.Interest!.Read)
            .Select(group => new Field(group.Key, group
                .SelectMany(r => r.Interest!.Keys.Select(key => (key, registration: r)))
                .GroupBy(x => x.key)
                .ToDictionary(bucket => bucket.Key, bucket => bucket.Select(x => x.registration).ToArray())))
            .ToArray();
    }

    public IEnumerable<DomainSubscriberRegistration> Match(object payload)
    {
        foreach (var subscriber in all) yield return subscriber;
        foreach (var field in fields)
            if (field.ByValue.TryGetValue(field.Read(payload), out var matches))
                foreach (var subscriber in matches) yield return subscriber;
    }
}
