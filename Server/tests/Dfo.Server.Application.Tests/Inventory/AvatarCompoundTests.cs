using System.Buffers.Binary;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.AvatarCompound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class AvatarCompoundTests
{
    internal sealed class Content : IAvatarCompoundDefinitionSource
    {
        public int Rate { get; set; }
        public int Grade1 { get; set; } = 2;
        public int Grade2 { get; set; } = 2;
        public string Part2 { get; set; } = "hat avatar";
        public ValueTask<AvatarCompoundDefinition?> ForJobAsync(byte job, CancellationToken ct) =>
            ValueTask.FromResult<AvatarCompoundDefinition?>(new(1, 2, [new(21, 1, 0, 0), new(899, 1, 1, 200), new(10008512, 1, 5, 400)],
                [new("hat avatar", Rate, Rate is 0 or 10000 ? 0 : 325, [new(42601, 1)], [new(39088, 1)])]));
        public async ValueTask<AvatarConverterDefinition?> ConverterAsync(byte job, int itemId, CancellationToken ct) =>
            (await ForJobAsync(job, ct))?.Converters.SingleOrDefault(x => x.ItemId == itemId);
        public ValueTask<AvatarCompoundItemDefinition?> ItemAsync(int id, CancellationToken ct) =>
            ValueTask.FromResult<AvatarCompoundItemDefinition?>(id switch
            {
                39086 => new(id, "hat avatar", Grade1, [0, 1], true, false),
                39087 => new(id, Part2, Grade2, [0, 1], true, false),
                39088 => new(id, "hat avatar", 2, [0, 1], true, false),
                42601 => new(id, "hat avatar", 3, [0, 1], true, false),
                _ => null,
            });
    }
    internal static ShopFixture Fixture(Content? content = null, Action<IServiceCollection>? configure = null, bool archive = true)
    {
        if (archive) Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        var f = new ShopFixture(s =>
        {
            if (archive)
            {
                Dfo.Server.Application.Tests.Support.ShopFixtureContent.RegisterArchive(s);
                s.AddSingleton<IItemPlacementDefinitionSource>(sp => new PvfItemPlacementDefinitionSource(sp.GetRequiredService<PvfArchiveProvider>()));
            }
            else
            {
                s.AddSingleton<IItemPlacementDefinitionSource, CompoundPlacement>();
                s.AddSingleton<IItemUseRuleDefinitionSource>(new FakeItemUseRules((21,
                    new(true, 0, 0, 1, ItemJobRestriction.Any, ItemPlaceRestriction.Anywhere))));
            }
            if (content is not null) s.AddSingleton<IAvatarCompoundDefinitionSource>(content);
            configure?.Invoke(s);
        });
        f.Sql("UPDATE characters SET job=0"); f.SetLevel(80);
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ICharacterContainerDomainService>().Register(f.Session.CharacterId,
            new PersistentItemContainer(ContainerId.ForCharacter(f.Session.CharacterId, InventoryContainerType.Avatar),
                new(InventoryContainerType.Avatar, 0), f.Services.GetRequiredService<IItemDomainStore>(),
                f.Services.GetRequiredService<IDomainTransactionAccessor>(), f.Services.GetRequiredService<IItemPlacementRuleService>(),
                f.Services.GetRequiredService<IItemSlotRuleService>())));
        return f;
    }
    // Wire/transaction tests declare only the two source avatars, two possible outputs and
    // material they exercise. Archive characterization keeps the real placement source above.
    private sealed class CompoundPlacement : IItemPlacementDefinitionSource
    {
        public ValueTask<ItemPlacement?> GetAsync(int id, CancellationToken ct) =>
            ValueTask.FromResult<ItemPlacement?>(id switch
            {
                39086 or 39087 or 39088 or 42601 => new(8, 1, new(BusinessInventorySpace.Avatar, 0, 209)) { WorldClass = ItemWorldClass.Avatar },
                21 => new(2, 1000, new(BusinessInventorySpace.Consumable, 0, 55)),
                _ => null,
            });
    }
    internal static async Task Seed(ShopFixture f, int box = 21, int count = 2)
    {
        await f.Seed(65, box, count);
        await f.SeedCore(0, StackableItemCore.Create(8, 39086, 12345), InventoryContainerType.Avatar);
        await f.SeedCore(1, StackableItemCore.Create(8, 39087, 54321), InventoryContainerType.Avatar);
    }
    private static AvatarCompoundInput Input(int target = 39088, byte category = 0, ushort ability = 0) =>
        new(new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.Avatar, 0), 39086,
            new(BusinessInventorySpace.Avatar, 1), 39087, target, ability, target == 1 ? (byte)1 : (byte)0, category);
    private static Task<AvatarCompoundResult> Roll(ShopFixture f, AvatarCompoundInput? input = null) =>
        AvatarCompoundDomainTestDriver.Compound(f, f.Session, input ?? Input());
    private static ValueTask Send(ShopFixture f, ushort sequence = 7, int target = 39088, byte category = 0) =>
        EffectRequestTransport.Send(f, new AvatarCompoundRequest(new(1, 0x63, 0, sequence), 65, 0, 39086, 1, 39087,
            target, 0, target == 1 ? (byte)1 : (byte)0, category));
    private static IEnumerable<byte[]> Bodies(ShopFixture f)
    {
        foreach (var message in f.Sender.Messages)
        {
            var registration = f.Services.GetServices<ServerMessageEncoderRegistration>().Single(x => x.MessageType == message.GetType());
            foreach (var frame in ((IServerMessageEncoder)f.Services.GetRequiredService(registration.EncoderType)).Encode(message))
                yield return frame[15..];
        }
    }
    [SkippableTheory]
    [InlineData(10007247, false, true, 101550582)]
    [InlineData(10007246, true, true, 101550582)]
    [InlineData(10007247, true, false, 101550582)]
    [InlineData(10007246, false, false, 101550582)]
    [InlineData(10007847, true, true, 39173)]
    [InlineData(10007848, true, true, 39174)]
    [InlineData(10007849, true, true, 39220)]
    [InlineData(10007850, true, true, 39221)]
    [InlineData(10008906, true, true, 39254)]
    [InlineData(10008907, true, true, 39255)]
    [InlineData(10008908, true, true, 101550535)]
    [InlineData(10008909, true, true, 101550536)]
    [InlineData(490703713, true, true, 101550601)]
    [InlineData(490703714, true, true, 101550602)]
    [InlineData(490704258, true, true, 101550612)]
    [InlineData(490704259, true, true, 101550613)]
    [InlineData(10007847, true, false, 101550582)]
    [InlineData(10008512, true, false, 101550582)]
    public async Task Bind_plus_uses_the_captured_a21_layout_and_requires_the_converters_grade(
        int converter, bool advancedIngredients, bool expectedSuccess, int target)
    {
        using var f = Fixture();
        int[] materials = advancedIngredients
            ? [101550513, 101550512, 101550514, 101550515, 101550543, 101550544, 101550545, 101550546]
            : [101550539, 101550540, 101550541, 101550542, 101550555, 101550556, 101550557, 101550558];
        await f.Seed(3, converter, 2);
        for (var index = 0; index < materials.Length; index++)
            await f.SeedCore(index, StackableItemCore.Create(8, materials[index], 12345 + index), InventoryContainerType.Avatar);
        var body = Convert.FromHexString(
            "FFFFFFFF40F71A0040F71A0074A5030000F6890D06010008000000CB890D060100CC890D060200CD890D060300CE890D060400DB890D060500DC890D060600DD890D060700DE890D0600000044F71A00D8220C770C2F243E5CF71A0039F66E01934485CF04000000320000000058CC3A5CF71A000032842E60F71A00708FEE00781AAD415CF71A00010000000CF81A00DA");
        if (advancedIngredients)
        {
            // This sample captured exactly the meaningful bytes of the Dream converter request.
            Convert.FromHexString("030000F6890D0601000800"
                + "0000B1890D060100B0890D060200B2890D060300B3890D06"
                + "0400CF890D060500D0890D060600D1890D060700D2890D06").CopyTo(body, 14);
        }
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17), target);
        var decoder = new AvatarCompoundPlusDecoder();
        if (!expectedSuccess)
        {
            await EffectRequestTransport.SendRaw(f, new(1, 0x447, 0, 7), body);
            Assert.Equal(new byte[] { 0, 0x16 }, Assert.Single(Bodies(f)));
            Assert.Equal(2, f.Count(converter));
            Assert.All(materials, item => Assert.Equal(1, f.Count(item)));
            Assert.Equal(0, f.Count(target));
            return;
        }

        var invalid = (byte[])body.Clone();
        invalid[14] = 4;
        await EffectRequestTransport.SendRaw(f, new(1, 0x447, 0, 7), invalid);
        Assert.Equal(new byte[] { 0, 0x16 }, Assert.Single(Bodies(f)));
        Assert.Equal(2, f.Count(converter));
        Assert.All(materials, item => Assert.Equal(1, f.Count(item)));
        Assert.Equal(0, f.Count(target));

        var request = (AvatarCompoundPlusRequest)decoder.Decode(new(1, 0x447, 0, 8), body);
        Assert.Equal(new BusinessSlot(BusinessInventorySpace.QuickSlot, 0), request.Input!.Material);
        Assert.Equal(materials, request.Input.Ingredients.Select(item => item.ItemId));
        await EffectRequestTransport.SendRaw(f, request.Metadata, body);
        var encoded = Bodies(f).ToArray();
        Assert.Equal(4, encoded.Length);
        var success = encoded[1];
        Assert.Equal(55, success.Length);
        Assert.Equal(1, success[0]);
        Assert.Equal(target, BinaryPrimitives.ReadInt32LittleEndian(success.AsSpan(7)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(success.AsSpan(11)));
        for (var index = 0; index < materials.Length; index++)
            Assert.Equal(index, BinaryPrimitives.ReadInt16LittleEndian(success.AsSpan(15 + 2 * index)));
        Assert.Equal(1, f.Count(converter));
        Assert.All(materials, item => Assert.Equal(0, f.Count(item)));
        Assert.Equal(1, f.Count(target));

        await EffectRequestTransport.SendRaw(f, request.Metadata, body);
        Assert.Equal(1, f.Count(converter));
        Assert.Equal(1, f.Count(target));
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        public List<(string Category, LogLevel Level, string Message)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => new Sink(this, categoryName);
        public void Dispose() { }
        private sealed class Sink(CapturedLogs owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => owner.Entries.Add((category, logLevel, formatter(state, exception)));
        }
    }

    private static byte[] BuildBindPlusBody(short converterMainSlot, int targetItemId, ushort ability, int[] ingredients)
    {
        var body = new byte[145];
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(14), converterMainSlot);
        body[16] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17), targetItemId);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(21), ability);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(23), (ushort)ingredients.Length);
        for (var i = 0; i < ingredients.Length; i++)
        {
            var offset = 25 + 6 * i;
            BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(offset), (short)i);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset + 2), ingredients[i]);
        }
        return body;
    }

    [SkippableTheory]
    [InlineData(10007246, false, 101550582, 29)]
    [InlineData(10007247, true, 101550582, 86)]
    [InlineData(10007847, false, 101550582, 86)]
    [InlineData(10007848, false, 101550582, 86)]
    [InlineData(10007849, false, 101550582, 86)]
    [InlineData(10007850, false, 101550582, 86)]
    [InlineData(10008906, false, 101550582, 86)]
    [InlineData(10008907, false, 101550582, 86)]
    [InlineData(10008908, false, 101550582, 86)]
    [InlineData(10008909, false, 101550582, 86)]
    public async Task Knight_is_refused_for_legacy_bind_plus_cubes_0_to_8_with_structured_log(
        int converter, bool normalIngredients, int target, byte level)
    {
        var logs = new CapturedLogs();
        using var f = Fixture(configure: s => s.AddSingleton<ILoggerProvider>(logs));
        f.Sql("UPDATE characters SET job=12");
        f.SetLevel(level);
        int[] materials = normalIngredients
            ? [413550006, 413550006, 413550007, 413550007, 413550008, 413550008, 413550009, 413550009]
            : [413550010, 413550010, 413550011, 413550011, 413550012, 413550012, 413550013, 413550013];
        await f.Seed(65, converter, 2);
        for (var i = 0; i < materials.Length; i++)
            await f.SeedCore(i, StackableItemCore.Create(8, materials[i], 20000 + i), InventoryContainerType.Avatar);

        var body = BuildBindPlusBody(65, target, 1, materials);
        await EffectRequestTransport.SendRaw(f, new(1, 0x447, 0, 11), body);

        Assert.Equal(new byte[] { 0, 0x16 }, Assert.Single(Bodies(f)));
        Assert.Equal(2, f.Count(converter));
        Assert.Equal(8, materials.Distinct().Sum(f.Count));
        Assert.Equal(0, f.Count(target));

        var entry = Assert.Single(logs.Entries,
            e => e.Category.EndsWith(nameof(GameAvatarCompoundPlusCommandHandler), StringComparison.Ordinal)
                && e.Message.Contains("Bind Plus rejected", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains($"character={f.Session.CharacterId}", entry.Message, StringComparison.Ordinal);
        Assert.Contains("job=12", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"level={level}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"converter={converter}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"target={target}", entry.Message, StringComparison.Ordinal);
        Assert.Contains("reason=InvalidChoice", entry.Message, StringComparison.Ordinal);
        Assert.Contains("detail=ConverterUse:JobMismatch", entry.Message, StringComparison.Ordinal);
    }

    [SkippableTheory]
    [InlineData(490703713, 29, 413550024, false, 1)]
    [InlineData(490703713, 30, 413550024, false, 1)]
    [InlineData(490703714, 29, 413550025, false, 1)]
    [InlineData(490704258, 29, 413550035, false, 1)]
    [InlineData(490704259, 30, 413550036, false, 1)]
    [InlineData(490703713, 29, 413500023, true, 0)]
    [InlineData(490704258, 29, 413500033, true, 0)]
    public async Task Knight_succeeds_for_bind_plus_cubes_9_to_12_at_level_29_and_30(
        int converter, byte level, int target, bool coat, ushort ability)
    {
        using var f = Fixture();
        f.Sql("UPDATE characters SET job=12");
        f.SetLevel(level);
        int[] materials = coat
            ? [413500010, 413500010, 413500011, 413500011, 413500012, 413500012, 413500013, 413500013]
            : [413550010, 413550010, 413550011, 413550011, 413550012, 413550012, 413550013, 413550013];
        await f.Seed(65, converter, 2);
        for (var i = 0; i < materials.Length; i++)
            await f.SeedCore(i, StackableItemCore.Create(8, materials[i], 30000 + i), InventoryContainerType.Avatar);

        var body = BuildBindPlusBody(65, target, ability, materials);
        var metadata = new GameMessageMetadata(1, 0x447, 0, 12);
        await EffectRequestTransport.SendRaw(f, metadata, body);

        var encoded = Bodies(f).ToArray();
        Assert.Equal(3, encoded.Length);
        var success = encoded[0];
        Assert.Equal(55, success.Length);
        Assert.Equal(1, success[0]);
        Assert.Equal(target, BinaryPrimitives.ReadInt32LittleEndian(success.AsSpan(7)));
        Assert.Equal(ability, BinaryPrimitives.ReadUInt16LittleEndian(success.AsSpan(11)));
        Assert.Equal(1, f.Count(converter));
        Assert.Equal(0, materials.Distinct().Sum(f.Count));
        Assert.Equal(1, f.Count(target));

        await EffectRequestTransport.SendRaw(f, metadata, body);
        Assert.Equal(1, f.Count(converter));
        Assert.Equal(1, f.Count(target));
    }

    [SkippableFact]
    public async Task Knight_succeeds_for_bind_plus_with_mixed_avatar_parts()
    {
        using var f = Fixture();
        f.Sql("UPDATE characters SET job=12");
        f.SetLevel(30);
        // 4 hats + 4 hairs -> rare coat 413500023 (A21 allows mixing the 8 regular avatar parts).
        int[] materials = [413550010, 413550011, 413550012, 413550013, 413560010, 413560011, 413560012, 413560013];
        await f.Seed(65, 490703713, 2);
        for (var i = 0; i < materials.Length; i++)
            await f.SeedCore(i, StackableItemCore.Create(8, materials[i], 35000 + i), InventoryContainerType.Avatar);

        var body = BuildBindPlusBody(65, 413500023, 3, materials);
        await EffectRequestTransport.SendRaw(f, new(1, 0x447, 0, 16), body);

        var encoded = Bodies(f).ToArray();
        Assert.Equal(3, encoded.Length);
        var success = encoded[0];
        Assert.Equal(55, success.Length);
        Assert.Equal(1, success[0]);
        Assert.Equal(413500023, BinaryPrimitives.ReadInt32LittleEndian(success.AsSpan(7)));
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(success.AsSpan(11)));
        Assert.Equal(1, f.Count(490703713));
        Assert.Equal(0, materials.Distinct().Sum(f.Count));
        Assert.Equal(1, f.Count(413500023));
    }

    [SkippableTheory]
    [InlineData("mixedJobMaterial", 490703713, 413550024, "InvalidAvatar", "IngredientJobMismatch")]
    [InlineData("wrongRecipeTarget", 490703713, 413550035, "InvalidChoice", "TargetNotInRecipe")]
    [InlineData("otherJobTarget", 490703713, 101550601, "InvalidChoice", "TargetJobMismatch")]
    public async Task Knight_bind_plus_rejects_invalid_materials_or_target_with_structured_log(
        string scenario, int converter, int target, string expectedReason, string expectedDetail)
    {
        var logs = new CapturedLogs();
        using var f = Fixture(configure: s => s.AddSingleton<ILoggerProvider>(logs));
        f.Sql("UPDATE characters SET job=12");
        f.SetLevel(30);
        int[] materials = [413550010, 413550010, 413550011, 413550011, 413550012, 413550012, 413550013,
            scenario == "mixedJobMaterial" ? 101550513 : 413550013];
        await f.Seed(65, converter, 2);
        for (var i = 0; i < materials.Length; i++)
            await f.SeedCore(i, StackableItemCore.Create(8, materials[i], 40000 + i), InventoryContainerType.Avatar);

        var body = BuildBindPlusBody(65, target, 1, materials);
        await EffectRequestTransport.SendRaw(f, new(1, 0x447, 0, 13), body);

        Assert.Equal(new byte[] { 0, 0x16 }, Assert.Single(Bodies(f)));
        Assert.Equal(2, f.Count(converter));
        Assert.Equal(8, materials.Distinct().Sum(f.Count));
        Assert.Equal(0, f.Count(target));

        var entry = Assert.Single(logs.Entries,
            e => e.Category.EndsWith(nameof(GameAvatarCompoundPlusCommandHandler), StringComparison.Ordinal)
                && e.Message.Contains("Bind Plus rejected", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("job=12", entry.Message, StringComparison.Ordinal);
        Assert.Contains("level=30", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"converter={converter}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"target={target}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"reason={expectedReason}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"detail={expectedDetail}", entry.Message, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task Bind_plus_malformed_payload_logs_warning_and_refuses()
    {
        var logs = new CapturedLogs();
        using var f = Fixture(configure: s => s.AddSingleton<ILoggerProvider>(logs));
        f.Sql("UPDATE characters SET job=12");
        f.SetLevel(30);

        await EffectRequestTransport.SendRaw(f, new(1, 0x447, 0, 14), new byte[12]);

        Assert.Equal(new byte[] { 0, 0x16 }, Assert.Single(Bodies(f)));
        var entry = Assert.Single(logs.Entries,
            e => e.Category.EndsWith(nameof(GameAvatarCompoundPlusCommandHandler), StringComparison.Ordinal)
                && e.Message.Contains("Bind Plus rejected", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains($"character={f.Session.CharacterId}", entry.Message, StringComparison.Ordinal);
        Assert.Contains("reason=InvalidRequest", entry.Message, StringComparison.Ordinal);
        Assert.Contains("detail=MalformedPayload", entry.Message, StringComparison.Ordinal);
    }

    [SkippableTheory]
    [InlineData(29, false)]
    [InlineData(80, false)]
    [InlineData(80, true)]
    public async Task Gunner_bind_plus_regression_covers_success_and_cross_job_refusal(byte level, bool mixKnightMaterial)
    {
        var logs = new CapturedLogs();
        using var f = Fixture(configure: s => s.AddSingleton<ILoggerProvider>(logs));
        f.Sql("UPDATE characters SET job=2");
        f.SetLevel(level);
        int[] materials = [47087, 47087, 47088, 47088, 47089, 47089, 47090, mixKnightMaterial ? 413550010 : 47090];
        await f.Seed(65, 490703713, 2);
        for (var i = 0; i < materials.Length; i++)
            await f.SeedCore(i, StackableItemCore.Create(8, materials[i], 50000 + i), InventoryContainerType.Avatar);

        var body = BuildBindPlusBody(65, 104550591, 1, materials);
        await EffectRequestTransport.SendRaw(f, new(1, 0x447, 0, 15), body);

        if (mixKnightMaterial)
        {
            Assert.Equal(new byte[] { 0, 0x16 }, Assert.Single(Bodies(f)));
            Assert.Equal(2, f.Count(490703713));
            Assert.Equal(0, f.Count(104550591));
            var entry = Assert.Single(logs.Entries,
                e => e.Category.EndsWith(nameof(GameAvatarCompoundPlusCommandHandler), StringComparison.Ordinal)
                    && e.Message.Contains("Bind Plus rejected", StringComparison.Ordinal));
            Assert.Contains("job=2", entry.Message, StringComparison.Ordinal);
            Assert.Contains("reason=InvalidAvatar", entry.Message, StringComparison.Ordinal);
            Assert.Contains("detail=IngredientJobMismatch", entry.Message, StringComparison.Ordinal);
            return;
        }

        var encoded = Bodies(f).ToArray();
        Assert.Equal(3, encoded.Length);
        Assert.Equal(55, encoded[0].Length);
        Assert.Equal(1, f.Count(490703713));
        Assert.Equal(1, f.Count(104550591));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transaction_consumes_two_inputs_and_box_and_creates_independent_outputs(bool rare)
    {
        using var f = Fixture(new() { Rate = rare ? 10000 : 0 }); await Seed(f);
        var oldUid = f.Scalar("SELECT MAX(core_uid) FROM item_slots WHERE list_type=1");
        var result = await Roll(f); Assert.Equal(AvatarCompoundRejection.None, result.Rejection);
        Assert.Equal(rare ? 2 : 1, result.Receipt!.Outputs.Length);
        Assert.Equal(0, f.Count(39086)); Assert.Equal(0, f.Count(39087)); Assert.Equal(1, f.Count(21));
        Assert.Equal(1, f.Count(39088)); Assert.Equal(rare ? 1 : 0, f.Count(42601));
        Assert.All(result.Receipt.Outputs, x => { Assert.True(x.Item.InstanceValue > 0); Assert.Equal(0, x.Item.Attribute);
            Assert.Equal(new byte[30], x.Item.AvatarDetail!.JewelSocket); Assert.Equal(0, x.Item.AvatarDetail.ExpireDate); });
        Assert.True(f.Scalar("SELECT MIN(core_uid) FROM item_slots WHERE list_type=1") > oldUid);
        Assert.Empty(f.Sender.Messages);
    }
    [SkippableTheory]
    [InlineData(false, 89)]
    [InlineData(true, 131)]
    public async Task Wire_success_contains_consumed_quantities_and_fixed_two_conditional_records(bool rare, int length)
    {
        using var f = Fixture(new() { Rate = rare ? 10000 : 0 }); await Seed(f);
        await Send(f); Assert.Single(f.Sender.Messages); var b = Assert.Single(Bodies(f));
        Assert.Equal(length, b.Length); Assert.Equal(1, b[0]); Assert.Equal(3, b[1]);
        Assert.Equal(1, b[2]); Assert.Equal(1, b[9]); Assert.Equal(0, b[16]);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(5)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(19)));
        Assert.Equal(39088, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(25)));
        Assert.Equal(30, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(35)));
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(69)));
        Assert.Equal(rare ? 42601 : 0, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(79)));
    }
    [SkippableTheory]
    [InlineData("material")]
    [InlineData("template")]
    [InlineData("slot")]
    [InlineData("target")]
    [InlineData("ability")]
    [InlineData("category")]
    [InlineData("part")]
    [InlineData("grade")]
    [InlineData("lock")]
    [InlineData("expire")]
    public async Task Rejections_leave_all_inputs_unchanged(string reason)
    {
        var content = new Content(); using var f = Fixture(content); await Seed(f);
        var input = Input();
        if (reason == "material") await f.Seed(65, 899, 2);
        if (reason == "template") input = input with { FirstItemId = 39087 };
        if (reason == "slot") input = input with { Second = input.First };
        if (reason == "target") input = input with { TargetItemId = 42601 };
        if (reason == "ability") input = input with { Ability = 99 };
        if (reason == "category") input = input with { Category = 2 };
        if (reason == "part") content.Part2 = "coat avatar";
        if (reason == "grade") content.Grade1 = 3;
        // An avatar keeps its deadline in the avatar detail, not the core expire time (#200).
        if (reason is "lock" or "expire") await f.SeedCore(0, StackableItemCore.Create(8, 39086, 12345) with
            { EquipmentLockId = reason == "lock" ? (byte)1 : (byte)0 }, InventoryContainerType.Avatar,
            avatarExpireDate: reason == "expire" ? 123 : 0);
        var before = f.StoredCore(0, InventoryContainerType.Avatar);
        var result = await Roll(f, input); Assert.Null(result.Receipt); Assert.NotEqual(AvatarCompoundRejection.None, result.Rejection);
        Assert.Equal(before, f.StoredCore(0, InventoryContainerType.Avatar)); Assert.Equal(1, f.Count(39087));
        Assert.Equal(0, f.Count(39088)); Assert.Equal(2, f.Count(reason == "material" ? 899 : 21));
    }
    [SkippableFact]
    public async Task Failure_after_creating_results_rolls_back_every_item_and_uid()
    {
        using var f = Fixture(new() { Rate = 10000 }); await Seed(f);
        var a = f.StoredCore(0, InventoryContainerType.Avatar);
        f.Sql("CREATE TRIGGER compound_failure BEFORE DELETE ON item_slots BEGIN SELECT RAISE(ABORT,'compound-failure'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => Roll(f));
        Assert.Equal(a, f.StoredCore(0, InventoryContainerType.Avatar)); Assert.Equal(2, f.Count(21));
        Assert.Equal(0, f.Count(39088)); Assert.Equal(0, f.Count(42601));
    }
    [SkippableFact]
    public async Task Concurrent_compounds_cannot_consume_the_same_pair_twice()
    {
        using var f = Fixture(new()); await Seed(f);
        var results = await Task.WhenAll(Roll(f), Roll(f)); Assert.Single(results, x => x.Receipt is not null);
        Assert.Equal(1, f.Count(21)); Assert.Equal(1, f.Count(39088));
    }
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Authoritative_job_and_level_refuse_unusable_avatars_without_spending(bool job)
    {
        using var f = Fixture(); await Seed(f);
        if (job) f.Sql("UPDATE characters SET job=1"); else f.SetLevel(1);
        var result = await Roll(f); Assert.Null(result.Receipt);
        Assert.Equal(1, f.Count(39086)); Assert.Equal(1, f.Count(39087)); Assert.Equal(2, f.Count(21));
    }
    [SkippableFact]
    public async Task Duplicate_wire_request_restores_UI_before_current_inventory_without_repeating_delta()
    {
        using var f = Fixture(new() { Rate = 10000 }); await Seed(f);
        await Send(f); f.Sender.Messages.Clear(); f.Sender.Batches.Clear(); await Send(f);
        Assert.True(Assert.IsType<AvatarCompoundResponse>(f.Sender.Messages[0]).Recovery);
        var recovery = Bodies(f).First(); Assert.Equal(26, recovery.Length); Assert.Equal(1, recovery[0]); Assert.Equal(0, recovery[1]);
        Assert.All(new[] { 4, 16 }, offset => Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(recovery.AsSpan(offset))));
        Assert.Contains(f.Sender.Messages.Skip(1), x => x is not AvatarCompoundResponse);
        Assert.Equal(1, f.Count(21)); Assert.Equal(1, f.Count(39088)); Assert.Equal(1, f.Count(42601));
    }
    [SkippableFact]
    public async Task Real_PVF_job_pool_materials_options_and_golden_random_mode_are_usable()
    {
        using var f = Fixture(); var source = f.Services.GetRequiredService<IAvatarCompoundDefinitionSource>();
        var definition = await source.ForJobAsync(0, default); Assert.NotNull(definition); Assert.Equal(8, definition.Parts.Length);
        Assert.Equal(new[] { 21, 899, 490700150 }, definition.Converters.Select(x => x.ItemId));
        Assert.Equal(200, definition.Converters.Single(x => x.Category == 1).RareRateBonus);
        var hat = Assert.Single(definition.Parts, x => x.EquipmentType == "hat avatar");
        Assert.Equal((900, 325), (hat.RareRate, hat.UpperRate)); Assert.Contains(hat.Advanced, x => x.ItemId == 39088);
        var target = await source.ItemAsync(39088, default); Assert.NotNull(target); Assert.Contains(0, target.Abilities);
        Assert.True(target.Jobs.IsValid); Assert.Equal(30, target.MinimumLevel);
        await Seed(f, 899); var result = await Roll(f, Input(1, 1)); Assert.NotNull(result.Receipt);
        Assert.Equal(1425, result.Receipt.RareRate); Assert.Contains(hat.Advanced, x => x.ItemId == result.Receipt.Outputs[0].Item.ItemId);
    }
    [SkippableTheory]
    [InlineData(10008512)]
    [InlineData(490700150)]
    public async Task Diamond_uses_the_job_bonus_for_both_the_package_and_the_listed_converter(int converter)
    {
        using var f = Fixture();
        await f.Seed(65, converter, 1);
        await f.SeedCore(0, StackableItemCore.Create(8, 101540751, 12345), InventoryContainerType.Avatar);
        await f.SeedCore(1, StackableItemCore.Create(8, 101540751, 54321), InventoryContainerType.Avatar);
        var input = Input(41907, 5) with { FirstItemId = 101540751, SecondItemId = 101540751 };
        var result = await Roll(f, input);
        Assert.Equal(AvatarCompoundRejection.None, result.Rejection);
        Assert.NotNull(result.Receipt);
        Assert.Equal(1575, result.Receipt.RareRate);
        Assert.Equal(1, f.Count(41907));
        Assert.Equal(0, f.Count(101540751));
        Assert.Equal(0, f.Count(converter));
    }

    [SkippableTheory]
    [InlineData(21, 5)]
    [InlineData(899, 5)]
    [InlineData(10008512, 1)]
    [InlineData(10008013, 5)]
    [InlineData(10007246, 5)]
    public async Task Mismatched_or_undeclared_converters_never_spend_materials(int converter, byte category)
    {
        using var f = Fixture();
        await Seed(f, converter);
        var result = await Roll(f, Input(category: category));
        Assert.Null(result.Receipt);
        Assert.Equal(2, f.Count(converter));
        Assert.Equal(1, f.Count(39086));
        Assert.Equal(1, f.Count(39087));
    }

    [Theory]
    [InlineData(1, 1, 900)]
    [InlineData(1, 2, 1062)]
    [InlineData(2, 2, 1225)]
    public async Task Probability_policy_has_three_tiers_and_golden_additive_bonus(int a, int b, int expected)
    {
        var content = new Content { Grade1 = a, Grade2 = b, Rate = 900 };
        var rule = new AvatarCompoundRuleService(content);
        var first = new ItemSnapshot { ItemId = 39086 }; var second = new ItemSnapshot { ItemId = 39087 };
        var normal = await rule.PlanAsync(0, 80, Input(), 21, first, second, 42, default);
        var gold = await rule.PlanAsync(0, 80, Input(category: 1), 899, first, second, 42, default);
        var diamond = await rule.PlanAsync(0, 80, Input(category: 5), 10008512, first, second, 42, default);
        Assert.Equal(expected + 400, diamond.RareRate);
        Assert.Equal(expected, normal.RareRate); Assert.Equal(expected + 200, gold.RareRate);
    }
    [Fact]
    public void Generic_full_snapshot_does_not_trigger_compound_UI_and_UI_recovery_needs_inventory()
    {
        Assert.False(ReplayProjectionNeeds.All.HasFlag(ReplayProjectionNeeds.AvatarCompound));
        Assert.Throws<InvalidDataException>(() => new ReplayProjectionRequest(ReplayProjectionNeeds.AvatarCompound, []).Validate());
        new ReplayProjectionRequest(ReplayProjectionNeeds.AvatarCompound | ReplayProjectionNeeds.Inventory, []).Validate();
    }
    [SkippableTheory]
    [InlineData(21)]
    [InlineData(23)]
    [InlineData(26)]
    public void Decoder_rejects_short_extra_and_bad_checksum(int length)
    {
        using var f = Fixture(new()); var r = f.Services.GetServices<GameMessageDecoderRegistration>().Single(x => x.Selector == 1 && x.Type == 0x63);
        var decoded = Assert.IsType<AvatarCompoundRequest>(((IGameMessageDecoder)f.Services.GetRequiredService(r.DecoderType)).Decode(GameMessageMetadata.Empty, new byte[length]));
        Assert.False(decoded.Valid);
    }
}
