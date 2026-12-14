using Dfo.Server.Data.Inventory;
using System.Text.Json;
using Dfo.Server.Host;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.ExpertJobs;
using Dfo.Server.Abstractions.World;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// args: items.jsonl out.jsonl
var dir = Path.Combine(Path.GetTempPath(), "harness-db-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
using var configuration = ServerConfiguration.Load([$"--Database:Path={Path.Combine(dir, "h.db")}"], out _);
using var host = Host.CreateDefaultBuilder([]).ConfigureAppConfiguration((_, s) => { s.Sources.Clear(); s.AddConfiguration(configuration); })
    .Compose(configuration).ConfigureLogging(l => l.ClearProviders()).Build();
var sp = host.Services;
T Get<T>() where T : notnull => sp.GetRequiredService<T>();
var useRules = Get<IItemUseEffectRuleService>();
var actions = Get<IStackableActionDefinitionSource>();
var experience = Get<IExperienceItemDefinitionSource>();
var expert = Get<IExpertJobDefinitionSource>();
var packages = Get<IPackageOpeningDefinitionSource>();
var teleports = Get<ITeleportConsumableRuleService>();
var lostLand = Get<ILostLandConsumableRuleService>();
var cargoStones = Get<ICargoTransportStoneDefinitionSource>();
var forging = Get<IEquipmentForgingContentSource>();
var sockets = Get<IItemSocketDefinitionSource>();
var avatarCompound = Get<IAvatarCompoundDefinitionSource>();
var recipes = Get<IRecipeContentSource>();
var expansions = Get<IInventoryExpansionRuleService>();
var reinforce = Get<IEquipmentReinforcementDefinitionSource>();
var outworldTable = await Get<IEquipmentOutworldContentSource>().GetAsync(default);
var outworldIds = outworldTable is null ? new HashSet<int>() : outworldTable.ClearMaterials.Keys.Concat(outworldTable.PurifyMaterials.Keys)
    .Concat(outworldTable.InvestMaterials.Keys).Concat(outworldTable.TwistMaterials.Keys).ToHashSet();
var lotteryCache = Get<ILotteryDefinitionCache>();
var lotteryRules = Get<ILotteryRuleService>();
try { Console.WriteLine("lottery cache " + await lotteryCache.InitializeAsync()); } catch (Exception e) { Console.WriteLine("lottery init failed " + e.Message); }

async Task<T?> Try<T>(Func<Task<T?>> f) { try { return await f(); } catch { return default; } }

var output = new StreamWriter(args[1]);
foreach (var line in File.ReadLines(args[0]))
{
    using var doc = JsonDocument.Parse(line);
    var id = doc.RootElement.GetProperty("Id").GetInt32();
    var rule = await Try(async () => await useRules.RuleForAsync(id, default));
    var ordinary = await Try(async () => await useRules.OrdinaryUseRuleAsync(id, default));
    var action = await Try(async () => await actions.GetAsync(id, default));
    var exp = await Try(async () => await experience.GetAsync(id, default));
    var drawing = await Try(async () => (object?)await expert.FindDrawingJobAsync(id, default));
    var package = await Try(async () => await packages.GetAsync(id, default));
    string? packageIssue = null;
    if (package is not null)
    {
        if (!package.Diagnostics.IsEmpty) packageIssue = "diag:" + string.Join("|", package.Diagnostics.Take(3));
        else if (package.PurchaseSelectionGroups > 0) packageIssue = "purchase-selection";
        else
        {
            var ids = package.FixedRewards.Select(r => r.ItemId)
                .Concat(package.Pools.SelectMany(p => p.Choices.Select(c => c.Reward.ItemId)))
                .Concat(package.Categories.SelectMany(c => c.Rewards.Select(r => r.ItemId))).Distinct().ToArray();
            foreach (var rid in ids)
            {
                var reward = await Try(async () => await packages.GetRewardAsync(rid, default));
                if (reward is null || !reward.Supported) { packageIssue = $"reward-unsupported:{rid}"; break; }
            }
        }
    }
    var teleport = await Try(async () => await teleports.RuleForAsync(id, default));
    var lost = await Try(async () => (bool?)await lostLand.SupportsAsync(id, default));
    var stone = await Try(async () => await Task.FromResult(cargoStones.Stone(id)));
    var forge = await Try(async () => await forging.GetConsumableAsync(id, default));
    var drill = await Try(async () => await sockets.DrillAsync(id, default));
    var compound = await Try(async () => await avatarCompound.ItemAsync(id, default));
    var recipe = await Try(async () => await recipes.GetAsync(id, default));
    var expansion = await Try(async () => await expansions.ItemAsync(id, 8, default));
    var reinforceKind = await Try(async () => (await reinforce.GetTicketAsync(id, default)) is not null ? "ticket"
        : (await reinforce.GetLuckyTicketAsync(id, default)) is not null ? "lucky"
        : (await reinforce.GetPortableToolAsync(id, default)) is not null ? "portable"
        : (await reinforce.GetProtectionAsync(id, default)) is not null ? "protect"
        : (await reinforce.GetProtectionAsync(id, default, EquipmentUpgradeKind.Amplification)) is not null ? "amp-protect" : null);
    var plus = false;
    foreach (var job in Enum.GetValues<QuestJobRequirement>())
        if (await Try(async () => await avatarCompound.PlusForJobAsync(id, job, default)) is not null) { plus = true; break; }
    output.WriteLine(JsonSerializer.Serialize(new
    {
        Id = id,
        RuleReadable = rule?.IsReadable,
        RuleConsumed = rule?.IsConsumedOnUse,
        RuleJobsValid = rule?.Jobs.IsValid,
        RulePlacesValid = rule?.Places.IsValid,
        RuleUnreadableDecl = rule?.HasUnreadableDeclaration,
        JobTokens = rule?.Jobs.UnrecognizedTokens,
        PlaceTokens = rule?.Places.UnrecognizedTokens,
        SharedEffect = rule?.SharedEffectSelector,
        Ordinary = ordinary is not null,
        Action = action?.Action,
        ActionReadable = action?.IsReadable,
        Exp = exp is null ? null : (bool?)exp.IsReadable,
        Drawing = drawing is not null,
        Package = package?.Kind.ToString(),
        PackageExpands = package?.ExpandsWhenGranted,
        PackageIssue = packageIssue,
        LotteryRoll = package is { Kind: OpeningPackageKind.Lottery } ? LotteryCheck(id) : null,
        LotteryOk = package is { Kind: OpeningPackageKind.Lottery } l && l.Pools.Length == 1 && l.Pools[0].Draws == 1 && !l.CumulativeWeights.IsEmpty,
        Teleport = teleport is not null,
        LostLand = lost == true,
        CargoStone = stone is not null,
        Forging = forge is not null,
        Drill = drill is not null,
        AvatarCompound = compound is not null,
        Recipe = recipe is not null,
        Expansion = expansion is not null,
        Reinforce = reinforceKind,
        Outworld = outworldIds.Contains(id),
        AvatarPlus = plus,
    }));
}
output.Flush();
string LotteryCheck(int id) { try { lotteryRules.Roll(id); return "ok"; } catch (Exception e) { return e.GetType().Name + ":" + e.Message; } }
Console.WriteLine("done");
