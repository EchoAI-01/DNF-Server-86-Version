using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.GameServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dfo.Server.Host.Tests.ContentWarmupExpectations;

namespace Dfo.Server.Host.Tests;

/// <summary>
/// Startup content warmup (spec RQ-091, appendix B "启动预热"). W1 runs inside S1's real-content host
/// (<see cref="AssertWarmedAsync"/>); W2 is structural; F1 pins the failure semantics.
/// </summary>
[Trait("Category", "Unit")]
public sealed partial class ContentWarmupTests
{
    private static ContentWarmupCoverage Inspect()
    {
        var types = ProductionTypes();
        var coverage = new ContentWarmupCoverage(FindHolders(types, ProductionSources()), Items, Initializers, Exemptions);
        var declared = Items.Select(item => item.Implementation).ToHashSet();
        foreach (var type in types.Where(t => !t.IsAbstract && typeof(IContentWarmup).IsAssignableFrom(t)))
            if (!declared.Contains(type)) coverage.Errors.Add($"{type.FullName}: undeclared warmup participant");
        Assert.Empty(coverage.Errors);
        return coverage;
    }

    [Fact]
    public void W2_every_lazy_or_first_use_index_holder_is_warmed_or_exempt_with_a_reason() => Inspect();

    [Fact]
    public void W2_rejects_an_unlisted_lazy_field_and_an_unlisted_first_use_index()
    {
        var found = FindHolders([typeof(UnlistedLazyHolder), typeof(UnlistedIndexHolder)],
            [("UnlistedIndexHolder.cs", "sealed class UnlistedIndexHolder\n{\n    public int[] Index => index ??= [1];\n}\n")]);

        var violations = new ContentWarmupCoverage(found, [], [], []).Errors;

        Assert.Contains(violations, v => v.Contains(typeof(UnlistedLazyHolder).FullName!) && v.Contains("value"));
        Assert.Contains(violations, v => v.Contains(typeof(UnlistedIndexHolder).FullName!) && v.Contains("index"));
    }

    [Fact]
    public void W2_exempting_one_field_does_not_hide_a_new_lazy_cache()
    {
        var found = FindHolders([typeof(MixedHolder)], []);
        var violations = new ContentWarmupCoverage(found, [], [],
            [new(typeof(MixedHolder), "waiting", typeof(Lazy<int>), "waiting is local scheduler state")]).Errors;
        Assert.Contains("newCache", Assert.Single(violations), StringComparison.Ordinal);
    }

    private sealed class MixedHolder
    {
        public readonly Lazy<int> waiting = new(() => 1);
        public readonly Lazy<int> newCache = new(() => 2);
    }

    [Theory]
    [InlineData("value", "", "without a reason")]
    [InlineData("value", "  ", "without a reason")]
    [InlineData("removed", "previous field", "stale exemption")]
    public void W2_rejects_invalid_exemptions(string field, string reason, string expected)
    {
        var owner = typeof(UnlistedLazyHolder);
        var coverage = new ContentWarmupCoverage(FindHolders([owner], []), [], [],
            [new(owner, field, typeof(Lazy<int>), reason)]);
        Assert.Contains(coverage.Errors, e => e.Contains($"{owner.FullName}.{field}") && e.Contains(expected));
    }

    [Fact]
    public void W2_rejects_removed_owners_and_changed_field_types()
    {
        var found = FindHolders([typeof(UnlistedLazyHolder)], []);
        var coverage = new ContentWarmupCoverage(found, [], [], [
            new(typeof(UnlistedIndexHolder), "index", typeof(int[]), "owner removed"),
            new(typeof(UnlistedLazyHolder), "value", typeof(Task<bool>), "was a pending wait")]);
        Assert.Contains(coverage.Errors, e => e.Contains("UnlistedIndexHolder.index: stale exemption"));
        Assert.Contains(coverage.Errors, e => e.Contains("UnlistedLazyHolder.value: stale exemption"));
    }

    [Fact]
    public void W2_rejects_duplicate_responsibility_before_indexing()
    {
        var owner = typeof(UnlistedLazyHolder);
        var item = new Item("test", typeof(Participant), null, [new(owner, owner)]);
        var coverage = new ContentWarmupCoverage(FindHolders([owner], []),
            [item, item with { Caches = [] }], [], [new(owner, "value", typeof(Lazy<int>), "on demand")]);
        Assert.Contains("test: duplicate declaration", coverage.Errors);
        Assert.Contains(coverage.Errors, e => e.Contains("UnlistedLazyHolder.value: duplicate coverage"));
    }

    [Fact]
    public void W2_rejects_unrelated_services_unknown_initializers_and_stale_caches()
    {
        var owner = typeof(UnlistedLazyHolder);
        var coverage = new ContentWarmupCoverage(FindHolders([owner], []),
            [new("test", typeof(Participant), null, [new(owner, typeof(IReplaceableSource)), new(owner, owner, "gone")])],
            [new(typeof(Participant), "invented startup action", [])], []);
        Assert.Contains(coverage.Errors, e => e.Contains("UnlistedLazyHolder") && e.Contains("IReplaceableSource"));
        Assert.Contains(coverage.Errors, e => e.Contains("gone: stale cache"));
        Assert.Contains(coverage.Errors, e => e.Contains("unknown startup action"));
    }

    [Fact]
    public void W1_explicit_cache_must_exist_and_be_loaded_before_second_warmup()
    {
        var owner = typeof(UnlistedIndexHolder);
        var index = new UnlistedIndexHolder();
        using var provider = new ServiceCollection().AddSingleton(index).BuildServiceProvider();
        ContentWarmupCoverage Check(string field) => new(FindHolders([owner], []),
            [new("test", typeof(Participant), null, [new(owner, owner, field, typeof(int[]))])], [], []);

        Assert.Contains(Check("gone").Errors, e => e.Contains("gone: stale explicit field"));
        var coverage = Check("index");
        Assert.Empty(coverage.Errors);
        var failure = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertHoldersLoaded(provider, coverage));
        Assert.Contains("UnlistedIndexHolder.index", failure.Message, StringComparison.Ordinal);
        _ = index.Index;
        AssertHoldersLoaded(provider, coverage);
    }

    [Fact]
    public void W1_rejects_missing_extra_duplicate_and_wrong_singleton_registrations()
    {
        var instance = new Participant("test", () => 1);
        using var provider = new ServiceCollection().AddSingleton(instance).BuildServiceProvider();
        var item = new Item("test", typeof(Participant), typeof(Participant), []);
        string[] Errors(params IContentWarmup[] actual) =>
            ContentWarmupCoverage.RegistrationErrors([item], actual, provider).ToArray();

        Assert.Empty(Errors(instance));
        Assert.Contains("test: missing registration", Errors());
        Assert.Contains("extra: unexpected registration", Errors(instance, new Participant("extra", () => 1)));
        Assert.Contains("test: duplicate registration", Errors(instance, instance));
        Assert.Contains(Errors(new Participant("test", () => 1)), e => e.Contains("test: different instance"));
        Assert.Equal(0, instance.Calls);
    }

    [Fact]
    public void W1_rejects_a_real_cache_attributed_to_an_unrelated_participant()
    {
        var instance = new Participant("unrelated", () => 1);
        using var provider = new ServiceCollection().AddSingleton(instance).AddSingleton(new UnlistedLazyHolder()).BuildServiceProvider();
        var owner = typeof(UnlistedLazyHolder);
        var item = new Item("unrelated", typeof(Participant), typeof(Participant), [new(owner, owner)]);
        var errors = ContentWarmupCoverage.RegistrationErrors([item], [instance], provider);
        Assert.Contains(errors, e => e.Contains("unrelated") && e.Contains("UnlistedLazyHolder"));
    }

    [Fact]
    public async Task F1_a_failing_item_is_logged_and_the_rest_still_warm()
    {
        var log = new Capture();
        var first = new Participant("first", () => 3);
        var broken = new Participant("broken", () => throw new InvalidOperationException("bad content"));
        var last = new Participant("last", () => 5);

        await ContentWarmup.RunAsync(true, () => [first, broken, last], log, CancellationToken.None);

        Assert.Equal([1, 1, 1], new[] { first.Calls, broken.Calls, last.Calls });
        var failure = Assert.Single(log.Entries, entry => entry.Message.StartsWith("Content warmup failed", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, failure.Level);
        Assert.Contains("broken", failure.Message, StringComparison.Ordinal);
        Assert.Equal("bad content", Assert.IsType<InvalidOperationException>(failure.Error).Message);
        Assert.Contains(log.Entries, entry => entry.Message.StartsWith("Content warmup finished: 3 items, 1 failed,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task F1_cancellation_is_not_swallowed()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var participant = new Participant("only", () => 1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ContentWarmup.RunAsync(true, () => [participant], new Capture(), cancelled.Token));
        Assert.Equal(0, participant.Calls);
    }

    [Fact]
    public async Task F1_cancellation_during_the_last_item_is_not_logged_as_an_optional_failure()
    {
        using var source = new CancellationTokenSource();
        var log = new Capture();
        var item = new Participant("last", () =>
        {
            source.Cancel();
            throw new OperationCanceledException(source.Token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ContentWarmup.RunAsync(true, () => [item], log, source.Token));
        Assert.Equal(1, item.Calls);
        Assert.DoesNotContain(log.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Switched_off_the_warmup_resolves_and_calls_no_participant()
    {
        var log = new Capture();
        var participant = new Participant("only", () => 1);
        var resolved = false;

        var items = await ContentWarmup.RunAsync(false, () => { resolved = true; return [participant]; }, log, CancellationToken.None);

        Assert.Equal(0, items);
        Assert.False(resolved);
        Assert.Equal(0, participant.Calls);
        var skipped = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Information, skipped.Level);
        Assert.StartsWith("Content warmup skipped by configuration", skipped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_participant_replaced_by_a_double_is_reported_and_not_warmed()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IReplaceableSource>(new ReplacementDouble());
        services.AddContentWarmup<IReplaceableSource>();
        await using var provider = services.BuildServiceProvider();
        var log = new Capture();

        var items = await ContentWarmup.RunAsync(true, provider.GetServices<IContentWarmup>, log, CancellationToken.None);

        Assert.Contains(ContentWarmupCoverage.RegistrationErrors([], provider.GetServices<IContentWarmup>(), provider),
            e => e.Contains("replaced service"));
        Assert.Equal(1, items);
        var skipped = Assert.Single(log.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.StartsWith("Content warmup skipped", skipped.Message, StringComparison.Ordinal);
        Assert.Contains(log.Entries, entry => entry.Message.StartsWith("Content warmup finished: 1 items, 0 failed,", StringComparison.Ordinal));
    }

    [Fact]
    public void The_switch_defaults_to_on_and_only_an_explicit_false_turns_it_off()
    {
        static IConfiguration With(string? value) =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [ContentWarmup.EnabledKey] = value }).Build();

        Assert.True(ContentWarmup.IsEnabled(null));
        Assert.True(ContentWarmup.IsEnabled(With(null)));
        Assert.True(ContentWarmup.IsEnabled(With("true")));
        Assert.False(ContentWarmup.IsEnabled(With("false")));
        Assert.Throws<InvalidOperationException>(() => ContentWarmup.IsEnabled(With("sometimes")));
    }

    /// <summary>
    /// W1: called by S1 once its real-content host has finished StartingAsync. Every participant is
    /// registered and answers with entries; every warmed holder's first-use fields are loaded, keyed
    /// caches over every key of their bounded key set.
    /// </summary>
    internal static async Task AssertWarmedAsync(IServiceProvider services, IEnumerable<string> hostLog)
    {
        var warmups = services.GetServices<IContentWarmup>().ToArray();
        var coverage = Inspect();
        Assert.Empty(ContentWarmupCoverage.RegistrationErrors(Items, warmups, services));

        // StartingAsync ran the warmup exactly once, every item succeeded.
        var log = hostLog.ToArray();
        var beforeWarmup = log.TakeWhile(line => !line.StartsWith("Content warmup:", StringComparison.Ordinal)).ToArray();
        foreach (var startup in Initializers)
        {
            Assert.Contains(beforeWarmup, line => line.Contains(startup.CompletionMessage, StringComparison.Ordinal));
            var root = services.GetRequiredService(startup.Service).GetType();
            foreach (var cache in startup.Caches)
                Assert.True(ContentWarmupCoverage.HasDependency(root, cache, services),
                    $"{startup.Service}: no dependency path to {cache.Owner.FullName}");
        }
        Assert.Single(log, line => line.StartsWith($"Content warmup finished: {Items.Count} items, 0 failed,", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => line.StartsWith("Content warmup failed", StringComparison.Ordinal)
            || line.StartsWith("Content warmup skipped", StringComparison.Ordinal));

        // Fields first: this is the state the host started with, before this check touches any participant.
        AssertHoldersLoaded(services, coverage);
        AssertKeySets(services, coverage);
        foreach (var warmup in warmups)
            Assert.True(await warmup.WarmAsync(CancellationToken.None) > 0, warmup.Name);
    }

    private static void AssertHoldersLoaded(IServiceProvider services, ContentWarmupCoverage coverage)
    {
        var missing = new List<string>();
        foreach (var (field, service) in coverage.Required)
        {
            var type = field.DeclaringType!;
            var instance = Locate(services.GetRequiredService(service), type)
                ?? throw new Xunit.Sdk.XunitException($"{type.FullName} is not reachable from {service.Name}");
            if (!IsLoaded(field.GetValue(instance)))
                missing.Add($"{type.Name}.{field.Name} was not loaded at startup");
        }
        Assert.Empty(missing);
    }

    private static void AssertKeySets(IServiceProvider services, ContentWarmupCoverage coverage)
    {
        var jobs = services.GetRequiredService<Abstractions.Characters.ICharacterStatRuleService>().SupportedCareers
            .Select(career => (object)career.Job).Distinct().ToArray();
        Assert.NotEmpty(jobs);
        Check(typeof(Abstractions.Characters.ICharacterSkillRuleService), "jobs", jobs);
        Check(typeof(ISkillRuleDefinitionSource), "catalogs", jobs);
        Check(typeof(IDropItemPoolSource), "_pools", Enum.GetValues<DropItemFamily>().Cast<object>());

        void Check(Type service, string name, IEnumerable<object> keys)
        {
            var field = Assert.Single(coverage.Required, p => p.Value == service && p.Key.Name == name).Key;
            var instance = Locate(services.GetRequiredService(service), field.DeclaringType!);
            var dictionary = Assert.IsAssignableFrom<IDictionary>(field.GetValue(instance));
            Assert.Superset(keys.ToHashSet(), dictionary.Keys.Cast<object>().ToHashSet());
        }
    }

    private static bool IsLoaded(object? value)
    {
        if (value is null) return false;
        var type = value.GetType();
        if (IsLazy(type)) return (bool)type.GetProperty("IsValueCreated")!.GetValue(value)!;
        if (value is IDictionary dictionary && IsLazyDictionary(type))
            return dictionary.Count > 0 && dictionary.Values.Cast<object>().All(IsLoaded);
        return true;
    }

    private static object? Locate(object root, Type target, int depth = 2)
    {
        if (target.IsInstanceOfType(root)) return root;
        if (depth == 0) return null;
        foreach (var field in root.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (field.FieldType.IsValueType || field.GetValue(root) is not { } child) continue;
            if (Locate(child, target, depth - 1) is { } hit) return hit;
        }
        return null;
    }

    /// <summary>
    /// A holder is a type with an instance field that is a <see cref="Lazy{T}"/> (or a concurrent map of
    /// them), found by reflection, or a field assigned with <c>??=</c>, found in source: a <c>??=</c>
    /// target counts when a type declared in that file has an instance field of that name.
    /// </summary>
    internal static IReadOnlyDictionary<Type, IReadOnlyList<FieldInfo>> FindHolders(
        IEnumerable<Type> types, IEnumerable<(string Path, string Text)> sources)
    {
        var all = types.Where(type => !type.Name.Contains('<')).ToArray();
        var found = new Dictionary<Type, HashSet<FieldInfo>>();
        void Add(Type type, FieldInfo field)
        {
            if (!found.TryGetValue(type, out var set)) found[type] = set = [];
            set.Add(field);
        }
        foreach (var type in all)
            foreach (var field in InstanceFields(type).Where(field => IsLazy(field.FieldType) || IsLazyDictionary(field.FieldType)))
                Add(type, field);
        foreach (var (_, text) in sources)
        {
            var declared = DeclaredType().Matches(text).Select(match => match.Groups["name"].Value).ToHashSet();
            foreach (var name in Coalesce().Matches(text).Select(match => match.Groups["name"].Value).Distinct())
                foreach (var type in all.Where(type => declared.Contains(SimpleName(type))))
                    if (InstanceFields(type).FirstOrDefault(field => field.Name == name) is { } field)
                        Add(type, field);
        }
        return found.ToDictionary(pair => pair.Key,
            pair => (IReadOnlyList<FieldInfo>)pair.Value.OrderBy(field => field.Name, StringComparer.Ordinal).ToArray());
    }

    private static Type[] ProductionTypes() =>
        [.. Assembly.Load("Dfo.Server.Application").GetTypes(), .. Assembly.Load("Dfo.Server.Infrastructure").GetTypes()];

    private static IEnumerable<(string Path, string Text)> ProductionSources()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "86JP.Server.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        foreach (var project in new[] { "Dfo.Server.Application", "Dfo.Server.Infrastructure" })
            foreach (var path in Directory.EnumerateFiles(Path.Combine(directory.FullName, "src", project), "*.cs", SearchOption.AllDirectories))
                if (!path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    yield return (path, File.ReadAllText(path));
    }

    private static IEnumerable<FieldInfo> InstanceFields(Type type) =>
        type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);

    private static string SimpleName(Type type) => type.Name.Split('`')[0];

    private static bool IsLazy(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Lazy<>);

    private static bool IsLazyDictionary(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ConcurrentDictionary<,>) && IsLazy(type.GetGenericArguments()[1]);

    [GeneratedRegex(@"(?<![\w.])(?:this\.)?(?<name>_?[A-Za-z]\w*)\s*\?\?=")]
    private static partial Regex Coalesce();

    [GeneratedRegex(@"\b(?:class|record|struct)\s+(?<name>\w+)")]
    private static partial Regex DeclaredType();

    private sealed class UnlistedLazyHolder
    {
        private readonly Lazy<int> value = new(() => 1);
        public int Value => value.Value;
    }

    private sealed class UnlistedIndexHolder
    {
        private int[]? index;
        public int[] Index => index ??= [1];
    }

    private interface IReplaceableSource;

    private sealed class ReplacementDouble : IReplaceableSource;

    private sealed class Participant(string name, Func<int> warm) : IContentWarmup
    {
        public int Calls { get; private set; }
        public string Name => name;

        public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(warm());
        }
    }

    private sealed class Capture : ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Error)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception), exception));
    }
}
