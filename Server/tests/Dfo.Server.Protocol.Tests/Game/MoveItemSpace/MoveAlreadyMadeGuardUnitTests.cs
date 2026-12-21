using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.MoveItemSpace;
using Dfo.Server.Protocol.Tests.Support;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Tests.Game.MoveItemSpace;

[Trait("Category", "Unit")]
public sealed class MoveAlreadyMadeGuardUnitTests
{
    private const int EquipmentId = 10018;
    private static readonly CharacterId Character = new(60);
    private static readonly NetworkConnectionId Connection = new("move-already-made-unit");
    private static readonly SelectedSessionIdentity Session = SelectedSessionIdentity.Create(
        new AccountId(6), Character, Connection, 1, 10011);
    private static readonly NetworkDispatchContext Dispatch = new(
        new NetworkConnectionContext(Connection, NetworkEndpointKind.Game, 10011));

    [Theory]
    [InlineData(InventoryContainerType.PersonalCargo, 12, InventoryContainerType.Main, 12)]
    [InlineData(InventoryContainerType.Main, 12, InventoryContainerType.PersonalCargo, 12)]
    [InlineData(InventoryContainerType.AccountCargo, 12, InventoryContainerType.Main, 12)]
    [InlineData(InventoryContainerType.Main, 12, InventoryContainerType.AccountCargo, 12)]
    [InlineData(InventoryContainerType.PersonalCargo, 2, InventoryContainerType.Main, 15)]
    public async Task Cargo_move_allows_duplicated_destination_iv_when_source_confirms_the_item_and_blocks_verbatim_replay(
        InventoryContainerType fromList,
        short fromSlot,
        InventoryContainerType toList,
        short toSlot)
    {
        var harness = Harness.Create();
        harness.Seed(fromList, fromSlot, EquipmentId);

        var fresh = await harness.MoveAsync(
            fromList, fromSlot, toList, toSlot,
            sourceInstanceValue: EquipmentId,
            destinationInstanceValue: EquipmentId);

        Assert.Equal(ItemMoveStatus.Moved, fresh.Status);
        Assert.Equal(EquipmentId, fresh.ItemId);
        Assert.Null(await harness.ReadAsync(fromList, fromSlot));
        Assert.Equal(EquipmentId, (await harness.ReadAsync(toList, toSlot))!.ItemId);

        var replay = await harness.MoveAsync(
            fromList, fromSlot, toList, toSlot,
            sourceInstanceValue: EquipmentId,
            destinationInstanceValue: EquipmentId);

        Assert.Equal(ItemMoveStatus.MoveAlreadyMade, replay.Status);
        Assert.Equal(EquipmentId, replay.ItemId);
        Assert.Null(replay.ObservedSource);
        Assert.NotNull(replay.ObservedDestination);
        Assert.Equal(EquipmentId, replay.ObservedDestination!.ItemId);
        Assert.Equal(1, replay.ObservedDestination.Count);
        Assert.Null(await harness.ReadAsync(fromList, fromSlot));
        Assert.Equal(EquipmentId, (await harness.ReadAsync(toList, toSlot))!.ItemId);
    }

    [Theory]
    [InlineData(InventoryContainerType.PersonalCargo)]
    [InlineData(InventoryContainerType.AccountCargo)]
    public async Task Reversed_cargo_move_succeeds_and_restatement_refusal_logs_both_iv_and_observed_slots(
        InventoryContainerType cargoList)
    {
        await TestGameplay.RunAsync(async () =>
        {
            var harness = Harness.Create();
            harness.Seed(InventoryContainerType.Main, 12, EquipmentId);

            // Fresh reversed drag: empty cargo slot 12 named as source, occupied bag slot 12 as destination.
            await harness.Handler.HandleAsync(
                Dispatch,
                new MoveItemSpaceRequest(
                    GameMessageMetadata.Empty,
                    new GameSlot(cargoList, 12), SourceInstanceValue: 0, MoveCount: 1,
                    new GameSlot(InventoryContainerType.Main, 12), DestinationInstanceValue: EquipmentId),
                CancellationToken.None);

            var ack = Assert.IsType<MoveItemSpaceResponse>(Assert.Single(harness.Sender.Sent));
            Assert.Null(ack.ErrorCode);
            Assert.Equal(EquipmentId, (await harness.ReadAsync(cargoList, 12))!.ItemId);
            Assert.Null(await harness.ReadAsync(InventoryContainerType.Main, 12));

            // Verbatim restatement of that reversed drag: cargo[12] now holds item, bag[12] is empty, srcIV=0, dstIV=EquipmentId.
            harness.Logger.Entries.Clear();
            await harness.Handler.HandleAsync(
                Dispatch,
                new MoveItemSpaceRequest(
                    GameMessageMetadata.Empty,
                    new GameSlot(cargoList, 12), SourceInstanceValue: 0, MoveCount: 1,
                    new GameSlot(InventoryContainerType.Main, 12), DestinationInstanceValue: EquipmentId),
                CancellationToken.None);

            var refusal = Assert.IsType<MoveItemSpaceResponse>(harness.Sender.Sent[^1]);
            Assert.Equal(MoveItemSpaceResponse.Silent, refusal.ErrorCode);
            Assert.Equal(EquipmentId, (await harness.ReadAsync(cargoList, 12))!.ItemId);
            Assert.Null(await harness.ReadAsync(InventoryContainerType.Main, 12));

            var log = Assert.Single(harness.Logger.Entries, entry =>
                entry.Message.Contains("refused as MoveAlreadyMade", StringComparison.Ordinal)).Message;
            Assert.Contains($"item {EquipmentId}", log);
            Assert.Contains($"from list {(byte)cargoList} slot 12 (iv=0, observed=item={EquipmentId} count=1", log);
            Assert.Contains($"to list {(byte)InventoryContainerType.Main} slot 12 (iv={EquipmentId}, observed=empty)", log);
        });
    }

    private sealed class Harness
    {
        private readonly CharacterContainerDomainService containers;
        private readonly InventoryMoveDomainService domain;
        private readonly MoveItemFixture fixture;

        public MoveItemSpaceHandler Handler { get; }
        public RecordingSender Sender { get; }
        public RecordingLogger Logger { get; }

        private Harness(
            CharacterContainerDomainService containers,
            InventoryMoveDomainService domain,
            MoveItemFixture fixture,
            MoveItemSpaceHandler handler,
            RecordingSender sender,
            RecordingLogger logger)
        {
            this.containers = containers;
            this.domain = domain;
            this.fixture = fixture;
            Handler = handler;
            Sender = sender;
            Logger = logger;
        }

        public static Harness Create()
        {
            var containers = new CharacterContainerDomainService(TestRequired.TransactionScope());
            var fixture = new MoveItemFixture();
            foreach (var type in (InventoryContainerType[])
                [InventoryContainerType.Main, InventoryContainerType.PersonalCargo, InventoryContainerType.AccountCargo])
            {
                TestGameplay.Run(() => containers.Register(Character, new SlotBook(type, Character, fixture)));
            }

            var slots = TestRequired.SlotsOver(containers);
            var movement = new ItemMovementDomainService(
                new ItemPlacementRuleService(new EquipmentPlacementSource(), new NoWearables()),
                new ItemSlotRuleService(),
                new AlwaysWearable(),
                mirrors: TestRequired.Absent<IItemMirrorDomainService>(), entries: TestRequired.Absent<Dfo.Server.Abstractions.Persistence.ICharacterEntryTable>());
            var domain = new InventoryMoveDomainService(
                slots,
                movement,
                creatures: TestRequired.Absent<ICreatureRuntimeDomainService>(),
                sessions: new OneSession(),
                cargo: new DirectCargoTransfer(slots, movement));
            var sender = new RecordingSender();
            var logger = new RecordingLogger();
            var handler = MoveItemProtocolTestDriver.Create(
                new OneSession(),
                new NoPublishedRuntime(),
                new MoveItemProtocolTestDriver.Execution(domain, fixture),
                sender,
                logger,
                null!,
                null!,
                TimeProvider.System);
            return new Harness(containers, domain, fixture, handler, sender, logger);
        }

        public void Seed(InventoryContainerType list, short slot, int itemId) =>
            ((SlotBook)containers.GetContainer(Character, list)).Seed(slot, itemId);

        public ValueTask<ItemMoveResult> MoveAsync(
            InventoryContainerType source,
            short sourceSlot,
            InventoryContainerType destination,
            short destinationSlot,
            int sourceInstanceValue,
            int destinationInstanceValue) =>
            fixture.RunAsync(() => domain.MoveAsync(
                new InventoryMoveRequest(
                    Character,
                    A21InventoryLayout.ToBusinessSlot(new GameSlot(source, sourceSlot)),
                    1,
                    A21InventoryLayout.ToBusinessSlot(new GameSlot(destination, destinationSlot)),
                    sourceInstanceValue,
                    destinationInstanceValue)
                { Session = Session },
                CancellationToken.None));

        public ValueTask<ItemSnapshot?> ReadAsync(InventoryContainerType list, short slot) =>
            ((SlotBook)containers.GetContainer(Character, list)).ReadSnapshotAsync(slot, CancellationToken.None);
    }

    private sealed class DirectCargoTransfer(
        IBusinessInventorySlotDomainService slots,
        IItemMovementDomainService movement) : ICargoTransferDomainService
    {
        public async ValueTask<ItemMoveOutcome> MoveAsync(
            SelectedSessionIdentity session,
            BusinessSlot source,
            BusinessSlot destination,
            int count,
            CancellationToken cancellationToken)
        {
            var from = slots.Find(session.CharacterId, source)!;
            var into = slots.Find(session.CharacterId, destination)!;
            var first = await from.Container.GetAsync(source.Index, cancellationToken).ConfigureAwait(false);
            var second = await into.Container.GetAsync(destination.Index, cancellationToken).ConfigureAwait(false);
            if (first is null && second is null)
                return new ItemMoveOutcome.Refused(ItemMoveRefusal.BothSlotsEmpty);
            if (first is null)
                (from, into) = (into, from);
            return await movement.MoveBetweenContainersAsync(from, into, count, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class SlotBook(InventoryContainerType type, CharacterId character, MoveItemFixture fixture)
        : LifecycleTestContainer(type, character, fixture)
    {
        public void Seed(int slotIndex, int itemId) => SeedItem(slotIndex, itemId, 1);
    }

    private sealed class EquipmentPlacementSource : IItemPlacementDefinitionSource
    {
        public ValueTask<ItemPlacement?> GetAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ItemPlacement?>(new ItemPlacement(
                1, 1, new BusinessSlotRange(BusinessInventorySpace.CarriedEquipment, 0, 55)));
    }

    private sealed class NoWearables : IEquipmentSlotDefinitionSource
    {
        public ValueTask<BusinessSlot?> GetAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<BusinessSlot?>(null);
    }

    private sealed class AlwaysWearable : IEquipmentWearDomainService
    {
        public ItemSnapshot UnsealForEquip(ItemSnapshot item) => item;
        public ValueTask<bool> CanWearAsync(CharacterId characterId, int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(true);
    }

    private sealed class OneSession : ISelectedSessionDomainService
    {
        public void EnterWorld(SelectedSessionIdentity session) { }
        public bool Fence(SelectedSessionIdentity session) => false;
        public SelectedSessionStanding? StandingOf(SelectedSessionIdentity session) =>
            new(SelectedSessionPhase.InWorld, false, false);
        public bool IsInWorld(SelectedSessionIdentity session) => true;
        public bool IsSelected(SelectedSessionIdentity session) => true;
        public bool TryGetInWorld(CharacterId characterId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SelectedSessionIdentity? session) { session = Session; return true; }
        public bool TryGetInWorld(ushort wireUserId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SelectedSessionIdentity? session) { session = Session; return true; }
        public bool TryGetInWorld(NetworkConnectionId connectionId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SelectedSessionIdentity? session) { session = Session; return true; }
        public SelectedSessionIdentity? Select(SelectedSessionIdentity session) => null;
        public bool ReleaseExact(SelectedSessionIdentity session) => false;
        public SelectedSessionIdentity? Find(AccountId accountId) => Session;
        public SelectedSessionIdentity? FindByCharacter(CharacterId characterId) => Session;
        public SelectedSessionIdentity? FindByWireUserId(ushort wireUserId) => Session;
        public SelectedSessionIdentity? FindByConnection(NetworkConnectionId connectionId) => Session;
    }

    private sealed class RecordingSender : IGameMessageSender
    {
        private readonly RecordedOutbound outbound = new();
        public List<IGameServerMessage> Sent =>
            [.. outbound.Explicits.SelectMany(call => call.Delivery.RequiredDirectMessages).Cast<IGameServerMessage>()];
        public ValueTask SendCmdAsync(NetworkConnectionId connectionId, IGameCmdMessage message, CancellationToken cancellationToken) =>
            outbound.Game.SendCmdAsync(connectionId, message, cancellationToken);
        public ValueTask SendNotiAsync(NetworkConnectionId connectionId, IGameNotiMessage message, CancellationToken cancellationToken) =>
            outbound.Game.SendNotiAsync(connectionId, message, cancellationToken);
        public ValueTask SendExplicitAsync(NetworkConnectionId requiredDirectConnectionId, GameExplicitMessageDelivery delivery, CancellationToken cancellationToken) =>
            outbound.Game.SendExplicitAsync(requiredDirectConnectionId, delivery, cancellationToken);
    }

    private sealed class RecordingLogger : ILogger<GameMoveItemSpaceCommandHandler>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class NoPublishedRuntime : ILegacySessionSnapshotFixture
    {
        public void Publish(SelectedSessionIdentity session, SelectCharacterResult result, bool shouldPersistPosition) =>
            throw new NotSupportedException();
        public void ReplaceExact(SelectedSessionIdentity session, SelectCharacterResult result) =>
            throw new NotSupportedException();
        public SelectCharacterResult GetRequired(SelectedSessionIdentity session) =>
            throw new NotSupportedException();
        public bool TryGet(SelectedSessionIdentity session, out SelectCharacterResult? result, out bool shouldPersistPosition)
        {
            result = null;
            shouldPersistPosition = false;
            return false;
        }
        public bool RemoveExact(SelectedSessionIdentity session) => false;
    }
}
