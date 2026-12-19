using System.Text.Json;
using System.Text.Json.Serialization;
using Dfo.Server.Application.Auction;
using Dfo.Server.Data.Auction;
using Dfo.Server.HttpApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace Dfo.Server.GmWeb;

/// <summary>The full-permission auction restock preset and its immediate actions.</summary>
internal static class GmAuctionEndpoints
{
    private const string Prefix = "/api/gm/v1/auction";
    private const int BodyLimit = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    internal static void Map(RouteGroupBuilder group)
    {
        var permission = new GmRequiredPermission(Dfo.Server.Data.Administration.GmPermission.All);
        Map("GET", "/settings", HttpRouteOperation.AuctionSettings,
            (HttpContext c) => new QueryAuctionRestockSettingsCommand(Secret(c)));
        Map("POST", "/settings", HttpRouteOperation.AuctionSettingsChange, async (HttpContext c) =>
        {
            var request = await Read<ChangeRequest>(c);
            if (request.Revision < 0) throw new ArgumentException("配置版本无效。");
            return new ChangeAuctionRestockSettingsCommand(Secret(c), request.Configuration, request.Revision);
        });
        Map("POST", "/restock", HttpRouteOperation.AuctionRestockNow,
            (HttpContext c) => new RestockAuctionCommand(Secret(c)));
        Map("POST", "/delist", HttpRouteOperation.AuctionDelist, async (HttpContext c) =>
        {
            var request = await Read<DelistRequest>(c);
            return new DelistAuctionCommand(Secret(c), new(request.Category, request.Rarity, request.ItemIds));
        });
        void Map(string method, string path, HttpRouteOperation operation, Delegate parser) =>
            GmRouteMapping.Map(group, method, Prefix + path, operation, parser, permission, GmFailurePolicy.Configuration);
    }

    private static string Secret(HttpContext c) => c.Request.Cookies[GmAccessBoundary.SessionCookie]!;

    private static async Task<T> Read<T>(HttpContext context)
    {
        if (!context.Request.HasJsonContentType() || context.Request.ContentLength is > BodyLimit)
            throw new ArgumentException("请求必须为 JSON，且不超过 64 KiB。");
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = BodyLimit;
        try
        {
            return await context.Request.ReadFromJsonAsync<T>(Json, context.RequestAborted)
                ?? throw new ArgumentException("请求字段缺失。");
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException or NotSupportedException)
        {
            throw new ArgumentException("请求字段无效。", error);
        }
    }

    private sealed record ChangeRequest(AuctionRestockConfiguration Configuration, long Revision);
    private sealed record DelistRequest(AuctionRestockCategory? Category, byte? Rarity, IReadOnlyList<int>? ItemIds);
}
