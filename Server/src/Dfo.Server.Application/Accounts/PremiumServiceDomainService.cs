using Dfo.Server.Application.PremiumContracts;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Application.Accounts;

internal sealed class PremiumServiceDomainService(IAccountPremiumTable table,
    IDomainTransactionAccessor transactions, TimeProvider clock, IPremiumServiceRuleService rules,
    IServerConfigService settings, ContractRegistry contracts) : IPremiumServiceDomainService
{
    private readonly bool blackDiamondEnabled = settings.GetConfig<bool>("Premium:BlackDiamondEnabled");
    private readonly ushort blackDiamondExtraFatigue = settings.GetConfig<ushort>("Premium:BlackDiamondExtraFatigue");
    public IAccountPremiumServices For(AccountId accountId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(accountId.Value);
        return new AccountServices(accountId, table, transactions, clock, rules, blackDiamondEnabled, blackDiamondExtraFatigue, contracts);
    }

    private sealed class AccountServices(AccountId accountId, IAccountPremiumTable table,
        IDomainTransactionAccessor transactions, TimeProvider clock, IPremiumServiceRuleService rules,
        bool blackDiamondEnabled, ushort blackDiamondExtraFatigue, ContractRegistry contracts) : IAccountPremiumServices
    {
        public ValueTask<AccountPremiumEntryState> AddDaysAsync(PremiumServiceType type, int days, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
            return ExtendAsync(type, TimeSpan.FromDays(days), cancellationToken);
        }

        public async ValueTask SetExpiryAsync(PremiumServiceType type, long expectedExpiry, long nextExpiry,
            CancellationToken cancellationToken)
        {
            if (transactions.Current is null || !ContractTermRuleService.CanExtend(type)
                || expectedExpiry < 0 || nextExpiry < expectedExpiry)
                throw new InvalidOperationException("Invalid decided premium change.");
            var current = (await table.ReadAsync(accountId, cancellationToken).ConfigureAwait(false))
                .SingleOrDefault(row => row.PremiumType == (int)type)?.ExpiresAtUnixSeconds ?? 0;
            if (current != expectedExpiry || await table.UpsertExpiryAsync(accountId, (int)type, nextExpiry,
                    cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Premium expiry changed during settlement.");
        }

        public ValueTask<IReadOnlyList<AccountPremiumEntryState>> ReadAsync(CancellationToken cancellationToken) =>
            ReadAtAsync(clock.GetUtcNow(), cancellationToken);
        public async ValueTask<IReadOnlyList<AccountPremiumEntryState>> ReadAtAsync(DateTimeOffset at, CancellationToken cancellationToken)
        {
            var rows = await table.ReadAsync(accountId, cancellationToken).ConfigureAwait(false);
            var entries = rows.Where(row => row.PremiumType != (int)PremiumServiceType.BlackDiamond)
                .Select(row => new AccountPremiumEntryState(row.PremiumType, row.ExpiresAtUnixSeconds)).ToList();
            // Rolling display period; eligibility is controlled by configuration, not this expiry.
            if (blackDiamondEnabled)
                entries.Add(new((int)PremiumServiceType.BlackDiamond, at.AddDays(365).ToUnixTimeSeconds()));
            return entries;
        }

        public ValueTask<ushort> GetExtraFatigueAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(blackDiamondEnabled ? blackDiamondExtraFatigue : (ushort)0);

        public ValueTask<double> GetBlackDiamondExperienceBonusRateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(blackDiamondEnabled ? rules.BlackDiamondExperienceBonusRate : 0d);

        public async ValueTask<bool> IsActiveAsync(PremiumServiceType type, CancellationToken cancellationToken)
        {
            if (type == PremiumServiceType.BlackDiamond) return blackDiamondEnabled;
            var rows = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var at = clock.GetUtcNow();
            return ContractTermRuleService.IsActive(rows, type, at);
        }

        public ValueTask<bool> HasBenefitAsync(PremiumBenefit benefit, CancellationToken cancellationToken) =>
            IsActiveAsync(contracts.ForBenefit(benefit), cancellationToken);

        public async ValueTask<AccountPremiumEntryState> ExtendAsync(PremiumServiceType type, TimeSpan duration,
            CancellationToken cancellationToken)
        {
            if (type == PremiumServiceType.BlackDiamond)
                throw new InvalidOperationException("Black diamond is controlled by server configuration, not purchases.");
            if (transactions.Current is null) throw new InvalidOperationException("Premium extension requires a transaction.");
            // Unknown legacy types remain round-trippable while their effects are migrated separately.
            if (!ContractTermRuleService.CanExtend(type)) throw new ArgumentOutOfRangeException(nameof(type));
            var rows = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var at = clock.GetUtcNow();
            var old = rows.SingleOrDefault(row => row.PremiumType == (int)type)?.ExpiresAtUnixSeconds ?? 0;
            var change = ContractTermRuleService.Decide(old, duration, at)
                ?? throw new ArgumentOutOfRangeException(nameof(duration));
            await SetExpiryAsync(type, change.Expected, change.Next, cancellationToken).ConfigureAwait(false);
            return new((int)type, change.Next);
        }
    }
}
