/* Types for the GM auction restock preset (/api/gm/v1/auction). Enum values are the JSON strings the
   server writes; nullable rule fields mean "follow the wider rule". */
export type AuctionRestockCategory = 'Equipment' | 'Material' | 'Consumable' | 'Gold';
export type AuctionRestockEquipmentFamily = 'Weapon' | 'Armor' | 'Accessory' | 'Title' | 'SpecialEquipment';

export const auctionCategories: [AuctionRestockCategory, string][] = [
  ['Equipment', '装备'], ['Material', '材料'], ['Consumable', '消耗品'], ['Gold', '金币寄售'],
];
export const auctionFamilies: [AuctionRestockEquipmentFamily, string][] = [
  ['Weapon', '武器'], ['Armor', '防具'], ['Accessory', '首饰'], ['Title', '称号'], ['SpecialEquipment', '特殊装备'],
];
export const rarityNames = ['普通', '高级', '稀有', '神器', '史诗', '传说', '神话'];
export const categoryName = (value: AuctionRestockCategory | null) => value ? auctionCategories.find(([key]) => key === value)?.[1] ?? value : '全部';

export type AuctionRestockEquipmentRule = {
  enabled: boolean; minimumRarity: number; maximumRarity: number; minimumLevel: number; maximumLevel: number;
  includeMagicSealed: boolean; normalToMagicPercent: number; families: AuctionRestockEquipmentFamily[];
  targetRowsMin: number; targetRowsMax: number;
  priceMultiplierPercent: number; priceRandomMinPercent: number; priceRandomMaxPercent: number;
};
export type AuctionRestockCategoryRule = {
  enabled: boolean; minimumRarity: number; maximumRarity: number; minimumLevel: number; maximumLevel: number;
  targetRowsMin: number; targetRowsMax: number; quantityMin: number; quantityMax: number;
  priceMultiplierPercent: number; priceRandomMinPercent: number; priceRandomMaxPercent: number;
};
export type AuctionRestockGoldRule = {
  enabled: boolean; targetRowsPerTier: number; referenceCeraPerMillion: number; priceMinPercent: number; priceMaxPercent: number;
};
export type AuctionRestockRarityRule = {
  category: AuctionRestockCategory; rarity: number; enabled: boolean;
  targetRowsMin: number | null; targetRowsMax: number | null; quantityMin: number | null; quantityMax: number | null;
};
export type AuctionRestockPriceRule = {
  category: AuctionRestockCategory | null; rarity: number | null;
  priceMultiplierPercent: number; priceRandomMinPercent: number; priceRandomMaxPercent: number;
};
export type AuctionRestockItemRule = {
  itemId: number; enabled: boolean | null;
  targetRowsMin: number | null; targetRowsMax: number | null; quantityMin: number | null; quantityMax: number | null;
  priceMultiplierPercent: number | null; priceRandomMinPercent: number | null; priceRandomMaxPercent: number | null;
};
export type AuctionRestockConfiguration = {
  enabled: boolean; fullWindowStartHour: number; fullWindowHours: number; listingHours: number;
  maxListingsPerSeller: number; expiredCleanupMinutes: number; maxInsertPerRun: number;
  equipment: AuctionRestockEquipmentRule; material: AuctionRestockCategoryRule; consumable: AuctionRestockCategoryRule;
  gold: AuctionRestockGoldRule; rarityRules: AuctionRestockRarityRule[]; priceRules: AuctionRestockPriceRule[];
  itemRules: AuctionRestockItemRule[];
};
export type AuctionRestockSummary = { activeEquipmentRows: number; activeStackableRows: number; activeGoldRows: number;
  activeBotSellers: number; largestSellerListingCount: number };
export type AuctionRestockCatalog = { equipmentTemplates: number; materialTemplates: number; consumableTemplates: number; goldTiers: number };
export type AuctionRestockSettings = { revision: number; configuration: AuctionRestockConfiguration; updatedAt: string | null;
  updatedBy: string | null; summary: AuctionRestockSummary; catalog: AuctionRestockCatalog };
export type AuctionRestockActionResult = { removed: number; inserted: number; equipment: number; material: number;
  consumable: number; gold: number };
export type AuctionRestockDelistRequest = { category: AuctionRestockCategory | null; rarity: number | null; itemIds: number[] | null };

export function categoryRule(config: AuctionRestockConfiguration, category: AuctionRestockCategory): AuctionRestockCategoryRule | undefined {
  return category === 'Material' ? config.material : category === 'Consumable' ? config.consumable : undefined;
}
export function withCategoryRule(config: AuctionRestockConfiguration, category: 'Material' | 'Consumable',
  change: (rule: AuctionRestockCategoryRule) => AuctionRestockCategoryRule): AuctionRestockConfiguration {
  return category === 'Material' ? { ...config, material: change(config.material) } : { ...config, consumable: change(config.consumable) };
}
/** Pair rule shared by the editor: both bounds are filled or both stay empty. */
export function rangeError(minimum: number | null, maximum: number | null, low: number, high: number, label: string) {
  if ((minimum === null) !== (maximum === null)) return `${label}上下限要同时填写`;
  if (minimum === null || maximum === null) return undefined;
  if (!Number.isInteger(minimum) || !Number.isInteger(maximum) || minimum < low || maximum > high) return `${label}要在 ${low}–${high}`;
  return minimum > maximum ? `${label}下限不能大于上限` : undefined;
}
function plainRangeError(minimum: number, maximum: number, low: number, high: number, label: string) {
  if (!Number.isInteger(minimum) || !Number.isInteger(maximum) || minimum < low || maximum > high) return `${label}要在 ${low}–${high}`;
  return minimum > maximum ? `${label}下限不能大于上限` : undefined;
}
function percentError(value: number, label: string) {
  return !Number.isInteger(value) || value < 1 || value > 1000 ? `${label}要在 1–1000%` : undefined;
}
/** First problem in the draft; mirrors the server's validation so an invalid preset is not submitted. */
export function configurationError(config: AuctionRestockConfiguration): string | undefined {
  if (!Number.isInteger(config.fullWindowStartHour) || config.fullWindowStartHour < 0 || config.fullWindowStartHour > 23) return '全量补货开始小时要在 0–23';
  if (!Number.isInteger(config.fullWindowHours) || config.fullWindowHours < 1 || config.fullWindowHours > 24) return '全量补货时长要在 1–24 小时';
  if (!Number.isInteger(config.listingHours) || config.listingHours < 1 || config.listingHours > 336) return '挂牌时长要在 1–336 小时';
  if (!Number.isInteger(config.maxListingsPerSeller) || config.maxListingsPerSeller < 1 || config.maxListingsPerSeller > 1000) return '每个卖家最多挂牌要在 1–1000';
  if (!Number.isInteger(config.expiredCleanupMinutes) || config.expiredCleanupMinutes < 1 || config.expiredCleanupMinutes > 525600) return '过期清理宽限要在 1–525600 分钟';
  if (!Number.isInteger(config.maxInsertPerRun) || config.maxInsertPerRun < 0 || config.maxInsertPerRun > 1000000) return '单次补货上限要在 0–1000000';
  const equipment = config.equipment;
  const equipmentError = plainRangeError(equipment.minimumRarity, equipment.maximumRarity, 0, 6, '装备稀有度')
    ?? plainRangeError(equipment.minimumLevel, equipment.maximumLevel, 0, 255, '装备等级')
    ?? plainRangeError(equipment.targetRowsMin, equipment.targetRowsMax, 0, 10000, '装备目标行数')
    ?? percentError(equipment.priceMultiplierPercent, '装备价格基准')
    ?? plainRangeError(equipment.priceRandomMinPercent, equipment.priceRandomMaxPercent, 1, 1000, '装备价格浮动');
  if (equipmentError) return equipmentError;
  if (equipment.normalToMagicPercent < 0 || equipment.normalToMagicPercent > 1000) return '普通装备相对魔法封印比例要在 0–1000%';
  for (const [rule, name] of [[config.material, '材料'], [config.consumable, '消耗品']] as [AuctionRestockCategoryRule, string][]) {
    const error = plainRangeError(rule.minimumRarity, rule.maximumRarity, 0, 6, `${name}稀有度`)
      ?? plainRangeError(rule.minimumLevel, rule.maximumLevel, 0, 255, `${name}等级`)
      ?? plainRangeError(rule.targetRowsMin, rule.targetRowsMax, 0, 10000, `${name}目标行数`)
      ?? plainRangeError(rule.quantityMin, rule.quantityMax, 1, 1000000, `${name}数量`)
      ?? percentError(rule.priceMultiplierPercent, `${name}价格基准`)
      ?? plainRangeError(rule.priceRandomMinPercent, rule.priceRandomMaxPercent, 1, 1000, `${name}价格浮动`);
    if (error) return error;
  }
  const gold = config.gold;
  if (!Number.isInteger(gold.targetRowsPerTier) || gold.targetRowsPerTier < 0 || gold.targetRowsPerTier > 100000) return '金币寄售每档目标行数要在 0–100000';
  if (!Number.isInteger(gold.referenceCeraPerMillion) || gold.referenceCeraPerMillion < 1 || gold.referenceCeraPerMillion > 1000000) return '金币寄售参考价要在 1–1000000 点券/百万';
  const goldError = percentError(gold.priceMinPercent, '金币寄售价格浮动下限') ?? percentError(gold.priceMaxPercent, '金币寄售价格浮动上限');
  if (goldError) return goldError;
  if (gold.priceMinPercent > gold.priceMaxPercent) return '金币寄售价格浮动下限不能大于上限';
  if (config.rarityRules.length > 100) return '稀有度规则最多 100 条';
  const rarityKeys = new Set<string>();
  for (const rule of config.rarityRules) {
    if (rule.category === 'Gold') return '金币寄售不使用稀有度规则';
    if (!Number.isInteger(rule.rarity) || rule.rarity < 0 || rule.rarity > 6) return '稀有度要在 0–6';
    const key = `${rule.category}:${rule.rarity}`;
    if (rarityKeys.has(key)) return `稀有度规则重复：${categoryName(rule.category)} ${rule.rarity}`;
    rarityKeys.add(key);
    const error = rangeError(rule.targetRowsMin, rule.targetRowsMax, 0, 10000, '稀有度目标行数')
      ?? rangeError(rule.quantityMin, rule.quantityMax, 1, 1000000, '稀有度数量');
    if (error) return error;
  }
  if (config.priceRules.length > 100) return '价格规则最多 100 条';
  const priceKeys = new Set<string>();
  for (const rule of config.priceRules) {
    if (rule.category === 'Gold') return '金币寄售价格使用金币寄售配置';
    const key = `${rule.category ?? '*'}:${rule.rarity ?? '*'}`;
    if (priceKeys.has(key)) return `价格规则重复：${categoryName(rule.category)} ${rule.rarity ?? '全部稀有度'}`;
    priceKeys.add(key);
    if (rule.rarity !== null && (!Number.isInteger(rule.rarity) || rule.rarity < 0 || rule.rarity > 6)) return '价格规则稀有度要在 0–6';
    const priceError = percentError(rule.priceMultiplierPercent, '价格规则倍率')
      ?? percentError(rule.priceRandomMinPercent, '价格规则浮动下限') ?? percentError(rule.priceRandomMaxPercent, '价格规则浮动上限');
    if (priceError) return priceError;
    if (rule.priceRandomMinPercent > rule.priceRandomMaxPercent) return '价格规则浮动下限不能大于上限';
  }
  if (config.itemRules.length > 100) return '单物品规则最多 100 条';
  const itemIds = new Set<number>();
  for (const rule of config.itemRules) {
    if (!Number.isInteger(rule.itemId) || rule.itemId <= 0) return '单物品规则的物品 ID 必须为正整数';
    if (itemIds.has(rule.itemId)) return `单物品规则重复：${rule.itemId}`;
    itemIds.add(rule.itemId);
    const error = rangeError(rule.targetRowsMin, rule.targetRowsMax, 0, 10000, '单物品目标行数')
      ?? rangeError(rule.quantityMin, rule.quantityMax, 1, 1000000, '单物品数量');
    if (error) return error;
    for (const [value, label] of [[rule.priceMultiplierPercent, '价格基准'], [rule.priceRandomMinPercent, '价格浮动下限'], [rule.priceRandomMaxPercent, '价格浮动上限']] as [number | null, string][])
      if (value !== null && (!Number.isInteger(value) || value < 1 || value > 1000)) return `单物品${label}要在 1–1000%`;
    if (rule.priceRandomMinPercent !== null && rule.priceRandomMaxPercent !== null && rule.priceRandomMinPercent > rule.priceRandomMaxPercent)
      return '单物品价格浮动下限不能大于上限';
  }
  return undefined;
}
