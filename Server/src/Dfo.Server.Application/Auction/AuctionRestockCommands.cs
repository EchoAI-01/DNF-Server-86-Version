using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Application.Administration;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.HttpOperations;
using Dfo.Server.Data.Auction;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Auction;

public sealed record QueryAuctionRestockSettingsCommand(string Secret) : HttpOperationCommand;
public sealed record ChangeAuctionRestockSettingsCommand(string Secret, AuctionRestockConfiguration Configuration, long Revision)
    : HttpOperationCommand;
public sealed record RestockAuctionCommand(string Secret) : HttpOperationCommand;
public sealed record DelistAuctionCommand(string Secret, AuctionRestockDelistRequest Request) : HttpOperationCommand;

/// <summary>Each GM auction route is one CMD; settings writes use the same optimistic revision as other config pages.</summary>
internal sealed class AuctionRestockCommandHandler(IAuctionRestockAdministrationDomainService administration, ICommandWorkUnits units)
    : ICommandHandler<QueryAuctionRestockSettingsCommand, HttpRouteReply>,
      ICommandHandler<ChangeAuctionRestockSettingsCommand, HttpRouteReply>,
      ICommandHandler<RestockAuctionCommand, HttpRouteReply>,
      ICommandHandler<DelistAuctionCommand, HttpRouteReply>
{
    public ValueTask<HttpRouteReply> HandleAsync(CommandExecutionContext context, QueryAuctionRestockSettingsCommand command,
        CancellationToken token) =>
        GmSettingsWork.Read(units, context, "query-auction-restock-settings",
            t => administration.ReadSettingsAsync(command.Secret, t), token);

    public ValueTask<HttpRouteReply> HandleAsync(CommandExecutionContext context, ChangeAuctionRestockSettingsCommand command,
        CancellationToken token) =>
        GmSettingsWork.Write(units, context, "change-auction-restock-settings",
            t => administration.ChangeSettingsAsync(command.Secret, command.Configuration, command.Revision, t), token);

    public ValueTask<HttpRouteReply> HandleAsync(CommandExecutionContext context, RestockAuctionCommand command,
        CancellationToken token) =>
        GmSettingsWork.Write(units, context, "restock-auction",
            t => administration.RestockNowAsync(command.Secret, t), token);

    public ValueTask<HttpRouteReply> HandleAsync(CommandExecutionContext context, DelistAuctionCommand command,
        CancellationToken token) =>
        GmSettingsWork.Write(units, context, "delist-auction",
            t => administration.DelistAsync(command.Secret, command.Request, t), token);
}

internal static class AuctionRestockCommandRegistration
{
    internal static IServiceCollection AddAuctionRestockCommands(this IServiceCollection services) =>
        services
            .AddInternalCommandHandler<QueryAuctionRestockSettingsCommand, HttpRouteReply, AuctionRestockCommandHandler>()
            .AddInternalCommandHandler<ChangeAuctionRestockSettingsCommand, HttpRouteReply, AuctionRestockCommandHandler>()
            .AddInternalCommandHandler<RestockAuctionCommand, HttpRouteReply, AuctionRestockCommandHandler>()
            .AddInternalCommandHandler<DelistAuctionCommand, HttpRouteReply, AuctionRestockCommandHandler>();
}
