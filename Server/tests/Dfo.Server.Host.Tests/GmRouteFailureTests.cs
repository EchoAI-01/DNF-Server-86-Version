using Dfo.Server.Abstractions.Initialization;
using Dfo.Server.Application.HttpOperations;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.PlayerPortal;
using Dfo.Server.GmWeb;
using Dfo.Server.HttpApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Host.Tests;

public sealed class GmRouteFailureTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Missing_or_unknown_policy_is_rejected_at_registration(int policy)
    {
        await using var app = WebApplication.CreateBuilder().Build();
        var group = app.MapGroup("/api/gm/v1");
        Assert.Throws<ArgumentOutOfRangeException>("policy", () =>
            GmRouteMapping.Map(group, "GET", "/unclassified", HttpRouteOperation.PlayerPortalSettings,
                () => Results.Ok(), new GmRequiredPermission(GmPermission.All), (GmFailurePolicy)policy));
    }

    [Fact]
    public async Task Registered_routes_keep_their_modules_failure_semantics()
    {
        await using var host = await GmTestHost.StartAsync();
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var portal = new List<HttpGameplayOperation>();
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<HttpGameplayOperation>() is not { } route) continue;
            var path = endpoint.RoutePattern.RawText!;
            if (path.StartsWith("/api/player/v1/", StringComparison.Ordinal))
            {
                await Expect(route, new PlayerPortalException(PlayerPortalRefusal.PortalClosed, "closed"), 403);
                continue;
            }
            const string prefix = "/api/gm/v1/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            switch (path[prefix.Length..].Split('/')[0])
            {
                case "player-portal":
                    portal.Add(route);
                    await Expect(route, new PlayerPortalException(PlayerPortalRefusal.SettingsConflict, "stale"), 409);
                    await Expect(route, new PlayerPortalException(PlayerPortalRefusal.Invalid, "invalid"), 400);
                    break;
                case "initialization" or "daily-refill" or "events" or "auction":
                    await Expect(route, new InitializationConflictException(), 409);
                    break;
                case "cera":
                    await Expect(route, new GmCeraException(GmCeraRefusal.Conflict, "conflict"), 409);
                    break;
                case "mail":
                    await Expect(route, new GmMailException(GmMailRefusal.Changed, "changed"), 409);
                    break;
                case "overview" or "accounts" or "characters":
                    await Expect(route, new ArgumentException("query"), 500);
                    break;
                case "auth" or "audit":
                    var failure = new InvalidOperationException("unhandled");
                    Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        route.Mapper.MapAsync(new DefaultHttpContext(), route.Operation, new HttpRouteReply(Error: failure)).AsTask()));
                    break;
                default:
                    Assert.Fail($"No failure expectation for {path}.");
                    break;
            }
        }
        Assert.Equal(5, portal.Count);
        // A new identity registered by the same module must not fall through to initialization.
        var next = (HttpRouteOperation)((int)Enum.GetValues<HttpRouteOperation>().Max() + 1);
        await Expect(portal[0] with { Operation = next }, new PlayerPortalException(PlayerPortalRefusal.SettingsConflict, "stale"), 409);

        async Task Expect(HttpGameplayOperation route, Exception error, int status)
        {
            var context = new DefaultHttpContext { RequestServices = host.Services };
            var result = await route.Mapper.MapAsync(context, route.Operation, new HttpRouteReply(Error: error));
            Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        }
    }
}
