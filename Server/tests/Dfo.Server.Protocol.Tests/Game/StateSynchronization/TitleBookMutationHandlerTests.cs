using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.TitleBook;
using Dfo.Server.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Tests.Game.StateSynchronization;

public sealed class TitleBookMutationHandlerTests
{
    [Theory]
    [InlineData(false, true, false)] [InlineData(true, true, false)]
    [InlineData(false, false, false)] [InlineData(true, false, false)]
    [InlineData(false, true, true)] [InlineData(false, false, true)]
    public async Task Thin_mutation_handler_passes_the_complete_native_input_and_exact_physical_connection(bool store, bool complete, bool replaceMirror)
    {
        var connection = new NetworkConnectionContext(new("title-ack"), NetworkEndpointKind.Game, 10011);
        var dispatch = new NetworkDispatchContext(connection);
        var input = new TitleBookMutationRequest(new(1, store ? (ushort)0x019C : (ushort)0x019D, 0, 1),
            store, replaceMirror ? 0x314D4254 : 3, replaceMirror ? 9 : 13, 26596, 4, 10, complete);
        var commands = new Commands();
        await new TitleBookMutationHandler(commands).HandleAsync(dispatch, input, default);
        var command = Assert.IsType<GameTitleBookMutationCommand>(Assert.Single(commands.Seen));
        Assert.Same(dispatch, command.Dispatch); Assert.Same(connection, command.Dispatch.Connection); Assert.Same(input, command.Input);
    }

    [Fact]
    public void Actual_registration_has_six_unique_bindings_five_direct_wholes_and_no_seven_fine_types()
    {
        var services = new ServiceCollection(); new ProtocolModule().ConfigureServices(services, new ConfigurationBuilder().Build());
        var rows = services.Where(x => x.ServiceType == typeof(CommandHandlerRegistration)).Select(x => (CommandHandlerRegistration)x.ImplementationInstance!).ToArray();
        var bindings = new[] { (65948, "GameTitleBookMutationCommand"), (65949, "GameTitleBookMutationCommand"),
            (65953, "GameAchievementTriggerCommand"), (65960, "GameQueryTitleBookCommand"), (66105, "GameSetTitleAppearanceCommand"), (66625, "GameWeeklyAttendanceCommand") };
        foreach (var (id, name) in bindings) {
            var row = Assert.Single(rows, r => r.ProtocolMessages?.Any(m => (int)m.MessageType == id) == true);
            Assert.Equal(name, row.CommandType.Name); Assert.Equal(CommandRouteKind.Protocol, row.Route); Assert.Empty(row.RegistrationExits ?? []); Assert.Equal(CommandSelfSettlementCapability.None, row.SelfSettlement);
        }
        foreach (var name in new[] { "StoreTitle", "WithdrawTitle", "EquipCarriedTitleReplacingMirror", "QueryTitleBook", "SetTitleAppearance", "ReconcileAchievement", "ClaimWeeklyAttendance" })
            Assert.DoesNotContain(typeof(ProtocolModule).Assembly.GetTypes(), t => t.Name == name + "Command" || t.Name == name + "CommandHandler");
    }

    [Trait("Category", "Unit")]
    [Theory]
    [InlineData(true, 3, 13, 26698, 1, 100, "TitleLocked", "store", 3, 13)]
    [InlineData(false, 0, 10, 26596, 4, 10, "OccupiedDestination", "withdraw", 0, 10)]
    [InlineData(false, 0x314D4254, 12, 26698, 4, 10, "InvalidMirrorSource", "replace", 0, 12)]
    public async Task Business_refusal_logs_info_with_action_slot_item_category_index_and_reason(
        bool store, int space, int slot, int itemId, int category, int index,
        string reason, string expectedAction, int expectedLogSpace, int expectedLogSlot)
    {
        var connection = new NetworkConnectionContext(new("title-refusal"), NetworkEndpointKind.Game, 10011);
        var dispatch = new NetworkDispatchContext(connection);
        var session = new SelectedSessionIdentity(
            new AccountId(49), new CharacterId(61), connection.ConnectionId, 1, 1, 10011);
        var logger = new RecordingLogger<GameTitleBookMutationCommandHandler>();
        var outbox = new RecordingOutbox();
        var resultSlot = space == 0x314D4254
            ? new BusinessSlot(BusinessInventorySpace.WornEquipment, 1)
            : A21InventoryLayout.ToBusinessSlot(new((InventoryContainerType)space, slot));
        var handler = new GameTitleBookMutationCommandHandler(
            new OneSession(session),
            new OneOnlineUser(connection, session),
            new StubTitles(new(false, reason, category, index, resultSlot)),
            new DirectUnits(),
            outbox,
            logger);
        var input = new TitleBookMutationRequest(
            new(1, store ? (ushort)0x019C : (ushort)0x019D, 0, 1),
            store, space, slot, itemId, category, index, true);
        var context = DomainCommandFixture.Context(Guid.NewGuid(), typeof(GameTitleBookMutationCommand), typeof(GameTitleBookMutationCommandHandler));

        var succeeded = await handler.HandleAsync(context, new GameTitleBookMutationCommand(dispatch, input), default);

        Assert.False(succeeded);
        var response = Assert.IsType<TitleBookMutationResponse>(Assert.Single(outbox.CmdMessages));
        Assert.Equal((byte)0x0A, response.Error);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains($"Title book {expectedAction} refused", entry.Message, StringComparison.Ordinal);
        Assert.Contains("character=61", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"space={expectedLogSpace}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"slot={expectedLogSlot}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"item={itemId}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"category={category}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"index={index}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"reason={reason}", entry.Message, StringComparison.Ordinal);
    }

    [Trait("Category", "Unit")]
    [Fact]
    public async Task Successful_mutation_does_not_log_refusal()
    {
        var connection = new NetworkConnectionContext(new("title-ok"), NetworkEndpointKind.Game, 10011);
        var dispatch = new NetworkDispatchContext(connection);
        var session = new SelectedSessionIdentity(
            new AccountId(49), new CharacterId(61), connection.ConnectionId, 1, 1, 10011);
        var logger = new RecordingLogger<GameTitleBookMutationCommandHandler>();
        var outbox = new RecordingOutbox();
        var handler = new GameTitleBookMutationCommandHandler(
            new OneSession(session),
            new OneOnlineUser(connection, session),
            new StubTitles(new(true, null, 4, 10, new(BusinessInventorySpace.WornEquipment, 1))),
            new DirectUnits(),
            outbox,
            logger);
        var input = new TitleBookMutationRequest(new(1, 0x019C, 0, 1), true, 3, 13, 26596, 4, 10, true);
        var context = DomainCommandFixture.Context(Guid.NewGuid(), typeof(GameTitleBookMutationCommand), typeof(GameTitleBookMutationCommandHandler));

        var succeeded = await handler.HandleAsync(context, new GameTitleBookMutationCommand(dispatch, input), default);

        Assert.True(succeeded);
        var response = Assert.IsType<TitleBookMutationResponse>(Assert.Single(outbox.CmdMessages));
        Assert.Null(response.Error);
        Assert.Empty(logger.Entries);
    }

    [Trait("Category", "Unit")]
    [Fact]
    public async Task Invalid_wire_request_for_selected_session_logs_info_and_refuses()
    {
        var connection = new NetworkConnectionContext(new("title-bad"), NetworkEndpointKind.Game, 10011);
        var dispatch = new NetworkDispatchContext(connection);
        var session = new SelectedSessionIdentity(
            new AccountId(49), new CharacterId(61), connection.ConnectionId, 1, 1, 10011);
        var logger = new RecordingLogger<GameTitleBookMutationCommandHandler>();
        var outbox = new RecordingOutbox();
        var handler = new GameTitleBookMutationCommandHandler(
            new OneSession(session),
            new OneOnlineUser(connection, session),
            new StubTitles(new(true, null, 0, 0, new(BusinessInventorySpace.WornEquipment, 1))),
            new DirectUnits(),
            outbox,
            logger);
        var input = new TitleBookMutationRequest(new(1, 0x019C, 0, 1), true, 3, 13, 26698, 9, 100, true);
        var context = DomainCommandFixture.Context(Guid.NewGuid(), typeof(GameTitleBookMutationCommand), typeof(GameTitleBookMutationCommandHandler));

        var succeeded = await handler.HandleAsync(context, new GameTitleBookMutationCommand(dispatch, input), default);

        Assert.False(succeeded);
        var response = Assert.IsType<TitleBookMutationResponse>(Assert.Single(outbox.CmdMessages));
        Assert.Equal((byte)0x0A, response.Error);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("reason=InvalidRequest", entry.Message, StringComparison.Ordinal);
        Assert.Contains("character=61", entry.Message, StringComparison.Ordinal);
    }

    private sealed class Commands : ICommandBus
    {
        public ValueTask<TInternal> SendInternalAsync<TInternal>(ICommand<TInternal> command, InternalCommandOrigin origin, CancellationToken ct = default) where TInternal : notnull =>
            ValueTask.FromException<TInternal>(new NotSupportedException("This protocol-only test double does not accept internal commands."));

        internal List<object> Seen = [];
        public ValueTask<R> SendAsync<R>(ICommand<R> command, CancellationToken ct = default) where R : notnull
        { Seen.Add(command); return ValueTask.FromResult((R)(object)true); }
    }

    private sealed class OneOnlineUser(NetworkConnectionContext connection, SelectedSessionIdentity session) : IOnlineUserQueryDomainService
    {
        private readonly OnlineUserSnapshot snapshot = new(new OnlineUserId(Guid.NewGuid()), connection, session.AccountId, session.CharacterId, OnlineUserState.CharacterActive, 1);
        public OnlineUserSnapshot GetRequired(OnlineUserId onlineUserId) => snapshot;
        public bool TryGetByConnection(NetworkConnectionId connectionId, out OnlineUserSnapshot? onlineUser)
        { onlineUser = snapshot; return true; }
    }

    private sealed class StubTitles(TitleBookMutationResult result) : ITitleBookDomainService
    {
        public ValueTask<IReadOnlyList<CharacterTitleBookCategoryState>> GetAsync(CharacterId character, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<InventoryItemState>> GetItemsAsync(CharacterId character, int category, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask PrepareAsync(CharacterId character, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> SetAppearanceAsync(CharacterId character, int appearanceItemId, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<TitleBookMutationResult> StoreAsync(CharacterId character, BusinessSlot source, int itemId, int category, int index, CancellationToken ct) => ValueTask.FromResult(result);
        public ValueTask<TitleBookMutationResult> WithdrawAsync(CharacterId character, BusinessSlot destination, int itemId, int category, int index, CancellationToken ct) => ValueTask.FromResult(result);
        public ValueTask<TitleBookMutationResult> EquipCarriedTitleReplacingMirrorAsync(CharacterId character, BusinessSlot source, int itemId, int category, int index, CancellationToken ct) => ValueTask.FromResult(result);
    }

    private sealed class DirectUnits : ICommandWorkUnits
    {
        public async ValueTask<CommandWriteResult<TResult>> WriteResultAsync<TResult>(CommandExecutionContext context, CommandWorkUnitDeclaration declaration,
            Func<CommandWorkUnit, CancellationToken, ValueTask<TResult>> action, CancellationToken cancellationToken = default) where TResult : notnull =>
            new CommandWriteResult<TResult>.Returned(await action(null!, cancellationToken).ConfigureAwait(false));
        public ValueTask<TResult> WriteAsync<TResult>(CommandExecutionContext context, CommandWorkUnitDeclaration declaration,
            Func<CommandWorkUnit, CancellationToken, ValueTask<TResult>> action, CancellationToken cancellationToken = default) where TResult : notnull =>
            action(null!, cancellationToken);
        public ValueTask<TResult> ReadOnlyAsync<TResult>(CommandExecutionContext context, CommandWorkUnitDeclaration declaration,
            Func<CancellationToken, ValueTask<TResult>> action, CancellationToken cancellationToken = default) where TResult : notnull =>
            action(cancellationToken);
    }

    private sealed class RecordingOutbox : IGameCommandOutbox
    {
        public List<IGameCmdMessage> CmdMessages { get; } = [];
        public ValueTask RegisterCmdAsync(NetworkConnectionId connectionId, IGameCmdMessage message, CancellationToken cancellationToken)
        { CmdMessages.Add(message); return ValueTask.CompletedTask; }
        public ValueTask RegisterNotiAsync(NetworkConnectionId connectionId, IGameNotiMessage message, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask RegisterBatchAsync(NetworkConnectionContext connection, IReadOnlyList<IGameServerMessage> messages, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask RegisterExplicitAsync(NetworkConnectionId connectionId, GameExplicitMessageDelivery delivery, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
