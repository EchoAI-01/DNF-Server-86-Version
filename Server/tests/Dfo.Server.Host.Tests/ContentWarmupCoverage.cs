using System.Reflection;
using Dfo.Server.Abstractions.Content;
using Microsoft.Extensions.DependencyInjection;
using static Dfo.Server.Host.Tests.ContentWarmupExpectations;

namespace Dfo.Server.Host.Tests;

/// <summary>Join an independent field scan to the declarations before inspecting any live values.</summary>
internal sealed class ContentWarmupCoverage
{
    internal List<string> Errors { get; } = [];
    internal Dictionary<FieldInfo, Type> Required { get; } = [];

    internal ContentWarmupCoverage(IReadOnlyDictionary<Type, IReadOnlyList<FieldInfo>> found,
        IEnumerable<Item> items, IEnumerable<Startup> initializers, IEnumerable<Exemption> exemptions)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var claimed = new HashSet<FieldInfo>();
        foreach (var item in items)
        {
            if (!names.Add(item.Name)) Errors.Add($"{item.Name}: duplicate declaration");
            if (!typeof(IContentWarmup).IsAssignableFrom(item.Implementation) ||
                item.Service is not null && !item.Service.IsAssignableFrom(item.Implementation))
                Errors.Add($"{item.Name}: invalid participant {item.Implementation.FullName} for {item.Service}");
            foreach (var cache in item.Caches) Cover(cache);
        }
        foreach (var startup in initializers)
        {
            if (string.IsNullOrWhiteSpace(startup.CompletionMessage) ||
                !startup.Service.GetMethods().Any(m => m.Name is "Initialize" or "InitializeAsync"))
                Errors.Add($"{startup.Service}: unknown startup action");
            foreach (var cache in startup.Caches) Cover(cache);
        }
        foreach (var exemption in exemptions)
        {
            var label = $"{exemption.Owner.FullName}.{exemption.Field}";
            if (string.IsNullOrWhiteSpace(exemption.Reason)) Errors.Add($"{label}: exempt without a reason");
            var field = found.GetValueOrDefault(exemption.Owner)?.SingleOrDefault(f => f.Name == exemption.Field);
            if (field is null || field.FieldType != exemption.FieldType)
                Errors.Add($"{label}: stale exemption, expected {exemption.FieldType}");
            else Claim(field);
        }
        foreach (var field in found.Values.SelectMany(fields => fields).Except(claimed))
            Errors.Add($"{field.DeclaringType}.{field.Name}: neither warmed nor exempt");

        bool Claim(FieldInfo field)
        {
            if (claimed.Add(field)) return true;
            Errors.Add($"{field.DeclaringType}.{field.Name}: duplicate coverage");
            return false;
        }

        void Cover(Cache cache)
        {
            var label = $"{cache.Owner.FullName}.{cache.Field ?? "*"}";
            if (!cache.Service.IsAssignableFrom(cache.Owner))
                Errors.Add($"{label}: not a {cache.Service}");
            // Explicit fields are for caches whose lock/assignment pattern is invisible to the scan.
            // A field also found by the scanner still has just one responsibility.
            if (cache.ExplicitType is not null)
            {
                var field = cache.Field is null ? null :
                    cache.Owner.GetField(cache.Field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field is null || field.FieldType != cache.ExplicitType)
                    Errors.Add($"{label}: stale explicit field, expected {cache.ExplicitType}");
                else if (Claim(field)) Required.Add(field, cache.Service);
                return;
            }

            var matches = found.GetValueOrDefault(cache.Owner) ?? [];
            if (cache.Field is not null) matches = matches.Where(f => f.Name == cache.Field).ToArray();
            if (matches.Count == 0) Errors.Add($"{label}: stale cache declaration");
            foreach (var field in matches)
                if (Claim(field)) Required.Add(field, cache.Service);
        }
    }

    internal static IEnumerable<string> RegistrationErrors(IEnumerable<Item> expected,
        IEnumerable<IContentWarmup> actual, IServiceProvider services)
    {
        var missing = expected.ToDictionary(item => item.Name, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var participant in actual)
        {
            var name = participant.Name;
            if (ContentWarmupRegistration.IsReplaced(participant))
                yield return $"{name}: replaced service";
            if (!seen.Add(name))
                yield return $"{name}: duplicate registration";
            else if (!missing.Remove(name, out var item))
                yield return $"{name}: unexpected registration";
            else if (participant.GetType() != item.Implementation)
                yield return $"{name}: expected {item.Implementation}, got {participant.GetType()}";
            else if (item.Service is not null && !ReferenceEquals(services.GetService(item.Service), participant))
                yield return $"{name}: different instance for {item.Service}";
            else
                foreach (var cache in item.Caches)
                    if (!HasDependency(item.Implementation, cache, services))
                        yield return $"{name}: no dependency path to {cache.Owner.FullName} via {cache.Service}";
        }
        foreach (var name in missing.Keys) yield return $"{name}: missing registration";
    }

    // Lazy factories can release captured references after loading. Check the declared injection
    // path without touching Lazy.Value or resolving arbitrary constructor arguments.
    internal static bool HasDependency(Type root, Cache cache, IServiceProvider services)
    {
        static bool DependsOn(Type consumer, Type service) => consumer.GetConstructors()
            .Any(ctor => ctor.GetParameters().Any(parameter => parameter.ParameterType == service));

        if (cache.Through is not { } via) return root == cache.Owner || DependsOn(root, cache.Service);
        return DependsOn(root, via) && services.GetService(via) is { } intermediate &&
            DependsOn(intermediate.GetType(), cache.Service);
    }
}
