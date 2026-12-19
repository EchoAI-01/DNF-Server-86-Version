using System.Text.Json;
using System.Text.Json.Serialization;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Initialization;
using Dfo.Server.Data.Auction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Auction;

internal sealed record AuctionRestockConfigurationSnapshot(
    long Revision,
    AuctionRestockConfiguration Configuration,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy);

internal interface IAuctionRestockConfigurationDomainService
{
    ValueTask<AuctionRestockConfigurationSnapshot> ReadAsync(CancellationToken cancellationToken);
    ValueTask<AuctionRestockConfigurationSnapshot> ReadEffectiveAsync(CancellationToken cancellationToken);
    ValueTask<AuctionRestockConfigurationSnapshot> SaveAsync(AuctionRestockConfiguration configuration,
        long expectedRevision, string actor, CancellationToken cancellationToken);
}

/// <summary>Reads, validates and saves the single auction restock preset.</summary>
internal sealed class AuctionRestockConfigurationDomainService(
    IAuctionRestockConfigurationStore store,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<AuctionRestockConfigurationDomainService> logger) : IAuctionRestockConfigurationDomainService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = false,
    };

    private readonly AuctionRestockConfiguration fallback = AuctionRestockConfiguration.Default with
    {
        Enabled = configuration.GetValue("Auction:Restock:Enabled", false),
    };

    public async ValueTask<AuctionRestockConfigurationSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var stored = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (stored is null)
            return new(0, fallback, null, null);
        try
        {
            var parsed = JsonSerializer.Deserialize<AuctionRestockConfiguration>(stored.Input, Json)
                ?? throw new InvalidDataException("拍卖行配置为空。");
            return new(stored.Revision, AuctionRestockConfigurationRules.Validate(parsed),
                stored.UpdatedAt, stored.UpdatedBy);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidDataException)
        {
            // Keep the stored revision so the page can overwrite the malformed row instead of being stuck on 409.
            logger.LogWarning(error, "Auction restock settings are malformed; using the fallback preset at revision {Revision}.", stored.Revision);
            return new(stored.Revision, fallback, stored.UpdatedAt, stored.UpdatedBy);
        }
    }

    /// <summary>The scheduled task keeps running on the fallback if an operator stored malformed JSON.</summary>
    public ValueTask<AuctionRestockConfigurationSnapshot> ReadEffectiveAsync(CancellationToken cancellationToken) =>
        ReadAsync(cancellationToken);

    public async ValueTask<AuctionRestockConfigurationSnapshot> SaveAsync(AuctionRestockConfiguration configuration,
        long expectedRevision, string actor, CancellationToken cancellationToken)
    {
        var validated = AuctionRestockConfigurationRules.Validate(configuration);
        var input = JsonSerializer.Serialize(validated, Json);
        if (!await store.SaveAsync(expectedRevision, input, clock.GetUtcNow(), actor, cancellationToken).ConfigureAwait(false))
            throw new InitializationConflictException();
        return await ReadAsync(cancellationToken).ConfigureAwait(false);
    }
}
