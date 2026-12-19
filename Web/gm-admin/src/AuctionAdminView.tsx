import { useEffect, useRef, useState } from 'react';
import { Button, Checkbox, Drawer, InputNumber, Popconfirm, Select, Switch, Table, Tag } from 'antd';
import { DeleteOutlined, PlusOutlined, ReloadOutlined, ShopOutlined, ThunderboltOutlined } from '@ant-design/icons';
import { api, ApiError } from './api';
import {
  auctionCategories, auctionFamilies, categoryName, configurationError, rarityNames,
  type AuctionRestockActionResult, type AuctionRestockCategory, type AuctionRestockCategoryRule, type AuctionRestockConfiguration,
  type AuctionRestockEquipmentFamily, type AuctionRestockEquipmentRule, type AuctionRestockGoldRule, type AuctionRestockItemRule,
  type AuctionRestockPriceRule, type AuctionRestockRarityRule, type AuctionRestockSettings,
} from './auctionApi';
import { bjTime, nf } from './format';
import { ItemSearch } from './ItemSearch';
import { ItemIcon, ItemName, briefOf, useItemDetails } from './itemInfo';
import { useNotiBar } from './NotiBar';
import { Banner, Field, KV, LockBanner, PageHead, Panel, Pill } from './ui';

/* 拍卖行托管补货：整份预设一次保存，配置版本用于冲突检测；立即补货/下架只作用于假人卖家的在售记录。 */
type Access = { onExpired: () => void; onDenied: () => void };
type Lock = 'conflict' | 'unknown';
type DelistCategory = 'All' | AuctionRestockCategory;
type PricePatch = { priceMultiplierPercent?: number | null; priceRandomMinPercent?: number | null; priceRandomMaxPercent?: number | null };

const rarityOptions = rarityNames.map((label, value) => ({ value, label: `${value} · ${label}` }));
const nonGoldCategories = auctionCategories.filter(([value]) => value !== 'Gold');

export function AuctionAdminView({ onExpired, onDenied }: Access) {
  const noti = useNotiBar();
  const [settings, setSettings] = useState<AuctionRestockSettings>();
  const [draft, setDraft] = useState<AuctionRestockConfiguration>();
  const [reading, setReading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [restocking, setRestocking] = useState(false);
  const [delisting, setDelisting] = useState(false);
  const [lock, setLock] = useState<Lock>();
  const [picker, setPicker] = useState<'rule' | 'delist'>();
  const [delistCategory, setDelistCategory] = useState<DelistCategory>('All');
  const [delistRarity, setDelistRarity] = useState<number | null>(null);
  const [delistItems, setDelistItems] = useState<number[]>([]);
  const alive = useRef(true);
  useEffect(() => { alive.current = true; void reload(); return () => { alive.current = false; }; }, []);
  const ruleDetails = useItemDetails('initialization', draft?.itemRules.map(rule => rule.itemId) ?? [], { onExpired, onDenied });
  const delistDetails = useItemDetails('initialization', delistItems, { onExpired, onDenied });
  const dirty = !!draft && !!settings && JSON.stringify(draft) !== JSON.stringify(settings.configuration);
  const error = draft ? configurationError(draft) : undefined;
  const locked = busy || restocking || delisting || !!lock || !settings || !draft;
  function routed(failure: unknown) {
    if (failure instanceof ApiError && failure.status === 401) { onExpired(); return true; }
    if (failure instanceof ApiError && failure.status === 403) { onDenied(); return true; }
    return false;
  }
  async function reload() {
    setReading(true);
    try {
      const value = await api<AuctionRestockSettings>('auction/settings');
      if (!alive.current) return;
      setSettings(value); setDraft(value.configuration); setLock(undefined);
    } catch (failure) { if (alive.current && !routed(failure)) noti.failure(failure, 'auction-settings'); }
    finally { if (alive.current) setReading(false); }
  }
  async function refreshSummary() {
    try {
      const previous = settings;
      const value = await api<AuctionRestockSettings>('auction/settings');
      if (!alive.current) return;
      setSettings(value);
      // Keep unsaved edits while refreshing the active-listing counters.
      if (!draft || !previous || JSON.stringify(draft) === JSON.stringify(previous.configuration)) setDraft(value.configuration);
    } catch (failure) { if (alive.current && !routed(failure)) noti.failure(failure, 'auction-settings'); }
  }
  async function save() {
    if (!settings || !draft || locked || !dirty || error) return false;
    setBusy(true);
    try {
      const value = await api<AuctionRestockSettings>('auction/settings', { configuration: draft, revision: settings.revision });
      if (!alive.current) return false;
      setSettings(value); setDraft(value.configuration);
      noti.success('拍卖行预设已保存');
      return true;
    } catch (failure) {
      if (!alive.current || routed(failure)) return false;
      if (failure instanceof ApiError && failure.status === 409) setLock('conflict');
      else if (!(failure instanceof ApiError) || failure.status >= 500) { setLock('unknown'); noti.failure(failure); }
      else noti.failure(failure);
      return false;
    } finally { if (alive.current) setBusy(false); }
  }
  async function saveAndRestock() {
    if (!settings || !draft || locked || error) return;
    if (dirty && !(await save())) return;
    await restock();
  }
  async function restock() {
    if (restocking || busy || lock || !settings) return;
    setRestocking(true);
    try {
      const result = await api<AuctionRestockActionResult>('auction/restock', {});
      if (!alive.current) return;
      noti.success(`补货完成：新增 ${nf(result.inserted)} 条，清理 ${nf(result.removed)} 条；装备 ${nf(result.equipment)}、材料 ${nf(result.material)}、消耗品 ${nf(result.consumable)}、金币 ${nf(result.gold)}`);
      await refreshSummary();
    } catch (failure) {
      if (!alive.current || routed(failure)) return;
      if (!(failure instanceof ApiError) || failure.status >= 500) { setLock('unknown'); noti.failure(failure); }
      else noti.failure(failure);
    } finally { if (alive.current) setRestocking(false); }
  }
  async function delist() {
    if (delisting || busy || lock || !settings) return;
    setDelisting(true);
    try {
      const result = await api<AuctionRestockActionResult>('auction/delist', {
        category: delistCategory === 'All' ? null : delistCategory,
        rarity: delistCategory === 'Gold' ? null : delistRarity,
        itemIds: delistItems.length > 0 ? delistItems : null,
      });
      if (!alive.current) return;
      noti.success(`已下架 ${nf(result.removed)} 条系统补货挂牌`);
      setDelistItems([]);
      await refreshSummary();
    } catch (failure) {
      if (!alive.current || routed(failure)) return;
      if (!(failure instanceof ApiError) || failure.status >= 500) { setLock('unknown'); noti.failure(failure); }
      else noti.failure(failure);
    } finally { if (alive.current) setDelisting(false); }
  }
  const edit = (change: (config: AuctionRestockConfiguration) => AuctionRestockConfiguration) =>
    setDraft(old => old ? change(old) : old);
  const editEquipment = (patch: Partial<AuctionRestockEquipmentRule>) =>
    edit(config => ({ ...config, equipment: { ...config.equipment, ...patch } }));
  const editCategory = (key: 'material' | 'consumable', patch: Partial<AuctionRestockCategoryRule>) =>
    edit(config => ({ ...config, [key]: { ...config[key], ...patch } }));
  const editGold = (patch: Partial<AuctionRestockGoldRule>) =>
    edit(config => ({ ...config, gold: { ...config.gold, ...patch } }));
  const editRarity = (index: number, patch: Partial<AuctionRestockRarityRule>) =>
    edit(config => ({ ...config, rarityRules: config.rarityRules.map((rule, at) => at === index ? { ...rule, ...patch } : rule) }));
  const editPrice = (index: number, patch: Partial<AuctionRestockPriceRule>) =>
    edit(config => ({ ...config, priceRules: config.priceRules.map((rule, at) => at === index ? { ...rule, ...patch } : rule) }));
  const editItem = (index: number, patch: Partial<AuctionRestockItemRule>) =>
    edit(config => ({ ...config, itemRules: config.itemRules.map((rule, at) => at === index ? { ...rule, ...patch } : rule) }));
  const addRarity = () => edit(config => {
    const used = new Set(config.rarityRules.map(rule => `${rule.category}:${rule.rarity}`));
    const category = nonGoldCategories.map(([value]) => value).find(value => [0, 1, 2, 3, 4, 5, 6].some(rarity => !used.has(`${value}:${rarity}`))) ?? 'Equipment';
    const rarity = [0, 1, 2, 3, 4, 5, 6].find(value => !used.has(`${category}:${value}`)) ?? 0;
    return { ...config, rarityRules: [...config.rarityRules, { category, rarity, enabled: true, targetRowsMin: null, targetRowsMax: null, quantityMin: null, quantityMax: null }] };
  });
  const addPrice = () => edit(config => ({ ...config, priceRules: [...config.priceRules, {
    category: null, rarity: null, priceMultiplierPercent: 100, priceRandomMinPercent: 78, priceRandomMaxPercent: 128,
  }] }));
  const addItemRule = (itemId: number) => edit(config => {
    if (config.itemRules.some(rule => rule.itemId === itemId)) return config;
    return { ...config, itemRules: [...config.itemRules, { itemId, enabled: null, targetRowsMin: null, targetRowsMax: null,
      quantityMin: null, quantityMax: null, priceMultiplierPercent: null, priceRandomMinPercent: null, priceRandomMaxPercent: null }] };
  });
  const remove = (key: 'rarityRules' | 'priceRules' | 'itemRules', index: number) =>
    edit(config => ({ ...config, [key]: config[key].filter((_, at) => at !== index) }));
  const percentFields = (rule: { priceMultiplierPercent: number | null; priceRandomMinPercent: number | null; priceRandomMaxPercent: number | null },
    on: (patch: PricePatch) => void, disabled: boolean, prefix: string) => <>
    <InputNumber<number> aria-label={`${prefix}价格基准`} min={1} max={1000} precision={0} value={rule.priceMultiplierPercent ?? undefined} disabled={disabled}
      onChange={value => on({ priceMultiplierPercent: value ?? null })} style={{ width: 76 }} addonAfter="%" />
    <InputNumber<number> aria-label={`${prefix}价格浮动下限`} min={1} max={1000} precision={0} value={rule.priceRandomMinPercent ?? undefined} disabled={disabled}
      onChange={value => on({ priceRandomMinPercent: value ?? null })} style={{ width: 76 }} addonAfter="%" />
    <InputNumber<number> aria-label={`${prefix}价格浮动上限`} min={1} max={1000} precision={0} value={rule.priceRandomMaxPercent ?? undefined} disabled={disabled}
      onChange={value => on({ priceRandomMaxPercent: value ?? null })} style={{ width: 76 }} addonAfter="%" />
  </>;
  const priceInputs = (rule: { priceMultiplierPercent: number; priceRandomMinPercent: number; priceRandomMaxPercent: number },
    on: (patch: PricePatch) => void, disabled: boolean, prefix: string) => <div className="price-grid">
    <span className="price-item"><span className="price-caption">基准倍率</span>
      <InputNumber<number> aria-label={`${prefix}价格基准`} min={1} max={1000} precision={0} value={rule.priceMultiplierPercent} disabled={disabled}
        onChange={value => on({ priceMultiplierPercent: value ?? 100 })} style={{ width: '100%' }} addonAfter="%" /></span>
    <span className="price-item"><span className="price-caption">随机浮动下限</span>
      <InputNumber<number> aria-label={`${prefix}价格浮动下限`} min={1} max={1000} precision={0} value={rule.priceRandomMinPercent} disabled={disabled}
        onChange={value => on({ priceRandomMinPercent: value ?? 1 })} style={{ width: '100%' }} addonAfter="%" /></span>
    <span className="price-item"><span className="price-caption">随机浮动上限</span>
      <InputNumber<number> aria-label={`${prefix}价格浮动上限`} min={1} max={1000} precision={0} value={rule.priceRandomMaxPercent} disabled={disabled}
        onChange={value => on({ priceRandomMaxPercent: value ?? 1 })} style={{ width: '100%' }} addonAfter="%" /></span>
  </div>;
  const categoryInputs = (rule: AuctionRestockCategoryRule, key: 'material' | 'consumable') => <>
    <Field label="稀有度范围" hint="0–6，包含两端">
      <span className="inline-fields">
        <InputNumber<number> aria-label={`${key} 最低稀有度`} min={0} max={6} precision={0} value={rule.minimumRarity} disabled={locked}
          onChange={value => editCategory(key, { minimumRarity: value ?? 0 })} style={{ width: 70 }} />
        <span className="faint">—</span>
        <InputNumber<number> aria-label={`${key} 最高稀有度`} min={0} max={6} precision={0} value={rule.maximumRarity} disabled={locked}
          onChange={value => editCategory(key, { maximumRarity: value ?? 0 })} style={{ width: 70 }} />
      </span>
    </Field>
    <Field label="等级范围">
      <span className="inline-fields">
        <InputNumber<number> aria-label={`${key} 最低等级`} min={0} max={255} precision={0} value={rule.minimumLevel} disabled={locked}
          onChange={value => editCategory(key, { minimumLevel: value ?? 0 })} style={{ width: 76 }} />
        <span className="faint">—</span>
        <InputNumber<number> aria-label={`${key} 最高等级`} min={0} max={255} precision={0} value={rule.maximumLevel} disabled={locked}
          onChange={value => editCategory(key, { maximumLevel: value ?? 0 })} style={{ width: 76 }} />
      </span>
    </Field>
    <Field label="目标行数区间" hint="每件物品补到多少行；窗口外只补完全缺失的物品">
      <span className="inline-fields">
        <InputNumber<number> aria-label={`${key} 目标行数下限`} min={0} max={10000} precision={0} value={rule.targetRowsMin} disabled={locked}
          onChange={value => editCategory(key, { targetRowsMin: value ?? 0 })} style={{ width: 80 }} />
        <span className="faint">—</span>
        <InputNumber<number> aria-label={`${key} 目标行数上限`} min={0} max={10000} precision={0} value={rule.targetRowsMax} disabled={locked}
          onChange={value => editCategory(key, { targetRowsMax: value ?? 0 })} style={{ width: 80 }} />
      </span>
    </Field>
    <Field label="每行数量区间" hint="每行随机取这个区间，并受物品叠加上限约束">
      <span className="inline-fields">
        <InputNumber<number> aria-label={`${key} 数量下限`} min={1} max={1000000} precision={0} value={rule.quantityMin} disabled={locked}
          onChange={value => editCategory(key, { quantityMin: value ?? 1 })} style={{ width: 86 }} />
        <span className="faint">—</span>
        <InputNumber<number> aria-label={`${key} 数量上限`} min={1} max={1000000} precision={0} value={rule.quantityMax} disabled={locked}
          onChange={value => editCategory(key, { quantityMax: value ?? 1 })} style={{ width: 86 }} />
      </span>
    </Field>
    <Field className="field-wide" label="价格" hint="基准倍率乘服务器基准价；每条挂牌再在浮动区间内随机取一个百分比">
      {priceInputs(rule, patch => editCategory(key, {
        priceMultiplierPercent: patch.priceMultiplierPercent ?? rule.priceMultiplierPercent,
        priceRandomMinPercent: patch.priceRandomMinPercent ?? rule.priceRandomMinPercent,
        priceRandomMaxPercent: patch.priceRandomMaxPercent ?? rule.priceRandomMaxPercent,
      }), locked, key === 'material' ? '材料' : '消耗品')}
    </Field>
  </>;
  if (!settings || !draft) {
    return <div className="page"><PageHead title="拍卖行"><Button size="small" icon={<ReloadOutlined />} loading={reading} onClick={() => void reload()}>重新读取</Button></PageHead>
      {reading ? <section className="panel"><div className="panel-body faint">正在读取拍卖行预设…</div></section> : null}</div>;
  }
  return <div className="page">
    <PageHead title="拍卖行" info="这里配置系统补货的托管拍卖行：范围、目标行数、数量区间和价格基准。玩家自己的挂牌不受影响。">
      <span className="faint small">版本 {settings.revision} · {settings.updatedBy ?? '默认预设'}{settings.updatedAt && <> · <span className="mono">{bjTime(settings.updatedAt)}</span></>}</span>
      {dirty && <Pill kind="attn">有未保存修改</Pill>}
      <Button size="small" icon={<ReloadOutlined />} loading={reading} disabled={busy || restocking || delisting} onClick={() => void reload()}>{lock ? '重新读取生效预设' : '刷新'}</Button>
      <Button size="small" type="primary" loading={busy} disabled={locked || !dirty || !!error} onClick={() => void save()}>保存预设</Button>
    </PageHead>
    {lock && <LockBanner onReload={() => void reload()} busy={reading} what="预设" label="重新读取生效预设" />}
    {error && <Banner kind="attn" icon={<ShopOutlined />} title="配置还需要调整">{error}</Banner>}
    <div className="grid g-2">
      <Panel title="当前在售" count="系统补货" label="当前在售">
        <KV rows={[
          ['装备', nf(settings.summary.activeEquipmentRows)],
          ['材料 / 消耗品', nf(settings.summary.activeStackableRows)],
          ['金币寄售', nf(settings.summary.activeGoldRows)],
          ['假人卖家', `${nf(settings.summary.activeBotSellers)} 个`],
          ['单卖家最多', `${settings.summary.largestSellerListingCount} / ${draft.maxListingsPerSeller} 条`],
        ]} />
      </Panel>
      <Panel title="PVF 可选模板" count="当前客户端" label="PVF 可选模板">
        <KV rows={[
          ['装备', `${nf(settings.catalog.equipmentTemplates)} 件`],
          ['材料', `${nf(settings.catalog.materialTemplates)} 件`],
          ['消耗品', `${nf(settings.catalog.consumableTemplates)} 件`],
          ['金币寄售档位', nf(settings.catalog.goldTiers)],
        ]} />
        <span className="faint small">模板来自当前加载的 PVF；启用单物品规则可以让本来被范围排除的物品重新上架。</span>
      </Panel>
    </div>
    <Panel title="运行参数" label="运行参数">
      <div className="fgrid">
        <Field label="自动补货" hint="关闭后定时任务不写入；立即补货仍可使用">
          <Switch className="switch-start" aria-label="自动补货" checked={draft.enabled} disabled={locked} onChange={value => edit(config => ({ ...config, enabled: value }))} />
        </Field>
        <Field label="全量补货开始" hint="北京时间 0–23 点">
          <InputNumber<number> aria-label="全量补货开始小时" min={0} max={23} precision={0} value={draft.fullWindowStartHour} disabled={locked}
            onChange={value => edit(config => ({ ...config, fullWindowStartHour: value ?? 0 }))} style={{ width: 110 }} addonAfter="点" />
        </Field>
        <Field label="全量补货时长" hint="窗口内把缺口补到目标行数">
          <InputNumber<number> aria-label="全量补货时长" min={1} max={24} precision={0} value={draft.fullWindowHours} disabled={locked}
            onChange={value => edit(config => ({ ...config, fullWindowHours: value ?? 1 }))} style={{ width: 110 }} addonAfter="小时" />
        </Field>
        <Field label="挂牌时长">
          <InputNumber<number> aria-label="挂牌时长" min={1} max={336} precision={0} value={draft.listingHours} disabled={locked}
            onChange={value => edit(config => ({ ...config, listingHours: value ?? 1 }))} style={{ width: 110 }} addonAfter="小时" />
        </Field>
        <Field label="每个卖家最多" hint="假人卖家号段内每条挂牌占一个位置">
          <InputNumber<number> aria-label="每个卖家最多挂牌" min={1} max={1000} precision={0} value={draft.maxListingsPerSeller} disabled={locked}
            onChange={value => edit(config => ({ ...config, maxListingsPerSeller: value ?? 1 }))} style={{ width: 110 }} addonAfter="条" />
        </Field>
        <Field label="过期清理宽限">
          <InputNumber<number> aria-label="过期清理宽限" min={1} max={525600} precision={0} value={draft.expiredCleanupMinutes} disabled={locked}
            onChange={value => edit(config => ({ ...config, expiredCleanupMinutes: value ?? 1 }))} style={{ width: 110 }} addonAfter="分钟" />
        </Field>
        <Field label="单次补货上限" hint="0 = 不限制；防止一次写入过多">
          <InputNumber<number> aria-label="单次补货上限" min={0} max={1000000} precision={0} value={draft.maxInsertPerRun} disabled={locked}
            onChange={value => edit(config => ({ ...config, maxInsertPerRun: value ?? 0 }))} style={{ width: 110 }} addonAfter="条" />
        </Field>
      </div>
    </Panel>
    <div className="grid g-2">
      <Panel title="装备" count={draft.equipment.enabled ? '启用' : '停用'} label="装备规则">
        <div className="sw-row"><span className="name">参与自动补货</span><Switch aria-label="装备启用" checked={draft.equipment.enabled} disabled={locked}
          onChange={value => editEquipment({ enabled: value })} /></div>
        <div className="fgrid" style={{ marginTop: 12 }}>
          <Field label="稀有度范围" hint="默认 2–3（最高神器）">
            <span className="inline-fields">
              <InputNumber<number> aria-label="装备最低稀有度" min={0} max={6} precision={0} value={draft.equipment.minimumRarity} disabled={locked}
                onChange={value => editEquipment({ minimumRarity: value ?? 0 })} style={{ width: 70 }} />
              <span className="faint">—</span>
              <InputNumber<number> aria-label="装备最高稀有度" min={0} max={6} precision={0} value={draft.equipment.maximumRarity} disabled={locked}
                onChange={value => editEquipment({ maximumRarity: value ?? 0 })} style={{ width: 70 }} />
            </span>
          </Field>
          <Field label="等级范围">
            <span className="inline-fields">
              <InputNumber<number> aria-label="装备最低等级" min={0} max={255} precision={0} value={draft.equipment.minimumLevel} disabled={locked}
                onChange={value => editEquipment({ minimumLevel: value ?? 0 })} style={{ width: 76 }} />
              <span className="faint">—</span>
              <InputNumber<number> aria-label="装备最高等级" min={0} max={255} precision={0} value={draft.equipment.maximumLevel} disabled={locked}
                onChange={value => editEquipment({ maximumLevel: value ?? 0 })} style={{ width: 76 }} />
            </span>
          </Field>
          <Field label="目标行数区间" hint="每件装备补到多少行">
            <span className="inline-fields">
              <InputNumber<number> aria-label="装备目标行数下限" min={0} max={10000} precision={0} value={draft.equipment.targetRowsMin} disabled={locked}
                onChange={value => editEquipment({ targetRowsMin: value ?? 0 })} style={{ width: 80 }} />
              <span className="faint">—</span>
              <InputNumber<number> aria-label="装备目标行数上限" min={0} max={10000} precision={0} value={draft.equipment.targetRowsMax} disabled={locked}
                onChange={value => editEquipment({ targetRowsMax: value ?? 0 })} style={{ width: 80 }} />
            </span>
          </Field>
          <Field label="普通 / 魔法封印" hint="普通装备行数预算占魔法封印行数的百分比">
            <span className="inline-fields"><InputNumber<number> aria-label="普通装备比例" min={0} max={1000} precision={0} value={draft.equipment.normalToMagicPercent} disabled={locked}
              onChange={value => editEquipment({ normalToMagicPercent: value ?? 0 })} style={{ width: 90 }} addonAfter="%" /></span>
          </Field>
          <Field className="field-wide" label="价格" hint="基准倍率乘服务器基准价；每条挂牌再在浮动区间内随机取一个百分比">
            {priceInputs(draft.equipment, patch => editEquipment({
              priceMultiplierPercent: patch.priceMultiplierPercent ?? draft.equipment.priceMultiplierPercent,
              priceRandomMinPercent: patch.priceRandomMinPercent ?? draft.equipment.priceRandomMinPercent,
              priceRandomMaxPercent: patch.priceRandomMaxPercent ?? draft.equipment.priceRandomMaxPercent,
            }), locked, '装备')}
          </Field>
        </div>
        <div className="sw-row"><span className="name">包含魔法封印装备</span><Switch aria-label="包含魔法封印装备" checked={draft.equipment.includeMagicSealed} disabled={locked}
          onChange={value => editEquipment({ includeMagicSealed: value })} /></div>
        <Field label="装备类型">
          <Checkbox.Group value={draft.equipment.families} disabled={locked} onChange={values => editEquipment({ families: values as AuctionRestockEquipmentFamily[] })}
            options={auctionFamilies.map(([value, label]) => ({ value, label }))} />
        </Field>
      </Panel>
      <Panel title="金币寄售" count={draft.gold.enabled ? '启用' : '停用'} label="金币寄售规则">
        <div className="sw-row"><span className="name">参与自动补货</span><Switch aria-label="金币寄售启用" checked={draft.gold.enabled} disabled={locked}
          onChange={value => editGold({ enabled: value })} /></div>
        <div className="fgrid" style={{ marginTop: 12 }}>
          <Field label="每档目标行数" hint="金币寄售按 17 个档位分别补货">
            <InputNumber<number> aria-label="金币寄售每档目标行数" min={0} max={100000} precision={0} value={draft.gold.targetRowsPerTier} disabled={locked}
              onChange={value => editGold({ targetRowsPerTier: value ?? 0 })} style={{ width: 110 }} addonAfter="条" />
          </Field>
          <Field label="参考价" hint="每百万金币参考多少点券；实际价格按浮动区间随机">
            <InputNumber<number> aria-label="金币寄售参考价" min={1} max={1000000} precision={0} value={draft.gold.referenceCeraPerMillion} disabled={locked}
              onChange={value => editGold({ referenceCeraPerMillion: value ?? 1 })} style={{ width: 130 }} addonAfter="点券/百万" />
          </Field>
          <Field label="价格浮动区间">
            <span className="inline-fields">
              <InputNumber<number> aria-label="金币寄售价格浮动下限" min={1} max={1000} precision={0} value={draft.gold.priceMinPercent} disabled={locked}
                onChange={value => editGold({ priceMinPercent: value ?? 1 })} style={{ width: 76 }} addonAfter="%" />
              <span className="faint">—</span>
              <InputNumber<number> aria-label="金币寄售价格浮动上限" min={1} max={1000} precision={0} value={draft.gold.priceMaxPercent} disabled={locked}
                onChange={value => editGold({ priceMaxPercent: value ?? 1 })} style={{ width: 76 }} addonAfter="%" />
            </span>
          </Field>
        </div>
      </Panel>
    </div>
    <div className="grid g-2">
      <Panel title="材料" count={draft.material.enabled ? '启用' : '停用'} label="材料规则">
        <div className="sw-row"><span className="name">参与自动补货</span><Switch aria-label="材料启用" checked={draft.material.enabled} disabled={locked}
          onChange={value => editCategory('material', { enabled: value })} /></div>
        <div className="fgrid" style={{ marginTop: 12 }}>{categoryInputs(draft.material, 'material')}</div>
      </Panel>
      <Panel title="消耗品" count={draft.consumable.enabled ? '启用' : '停用'} label="消耗品规则">
        <div className="sw-row"><span className="name">参与自动补货</span><Switch aria-label="消耗品启用" checked={draft.consumable.enabled} disabled={locked}
          onChange={value => editCategory('consumable', { enabled: value })} /></div>
        <div className="fgrid" style={{ marginTop: 12 }}>{categoryInputs(draft.consumable, 'consumable')}</div>
      </Panel>
    </div>
    <Panel title="按稀有度覆盖（可选）" count={draft.rarityRules.length} label="按稀有度覆盖" tools={<Button size="small" icon={<PlusOutlined />} disabled={locked || draft.rarityRules.length >= 100}
      onClick={addRarity}>添加覆盖</Button>}>
      <span className="faint small">它不是整个稀有度的总上架量，而是在上方分类规则之上按“分类 + 稀有度”覆盖：目标行数 = 该稀有度每件物品补多少条挂牌；每行数量 = 每条挂牌随机多少个。留空跟随分类规则；关闭“启用”会排除该稀有度（单物品“允许”优先）。例如“装备 · 神器 · 目标行数 8”表示每件神器装备补 8 行。</span>
      <Table<AuctionRestockRarityRule> size="small" rowKey={(rule, index) => `rarity-${rule.category}-${rule.rarity}-${index}`} dataSource={draft.rarityRules} pagination={false}
        scroll={{ x: 900 }} locale={{ emptyText: '没有稀有度覆盖，全部跟随分类规则' }} columns={[
          { title: '分类', key: 'category', width: 120, render: (_, rule, index) => <Select size="small" aria-label="稀有度分类" value={rule.category} disabled={locked}
            options={nonGoldCategories.map(([value, label]) => ({ value, label }))} onChange={value => editRarity(index, { category: value as AuctionRestockCategory })} /> },
          { title: '稀有度', key: 'rarity', width: 140, render: (_, rule, index) => <Select size="small" aria-label="稀有度值" value={rule.rarity} disabled={locked} options={rarityOptions}
            onChange={value => editRarity(index, { rarity: value })} /> },
          { title: '启用', key: 'enabled', width: 80, render: (_, rule, index) => <Switch size="small" aria-label="稀有度规则启用" checked={rule.enabled} disabled={locked}
            onChange={value => editRarity(index, { enabled: value })} /> },
          { title: '目标行数', key: 'rows', width: 190, render: (_, rule, index) => <span className="inline-fields">
            <InputNumber<number> aria-label="稀有度目标行数下限" min={0} max={10000} precision={0} value={rule.targetRowsMin} disabled={locked}
              onChange={value => editRarity(index, { targetRowsMin: value ?? null })} style={{ width: 76 }} />
            <span className="faint">—</span>
            <InputNumber<number> aria-label="稀有度目标行数上限" min={0} max={10000} precision={0} value={rule.targetRowsMax} disabled={locked}
              onChange={value => editRarity(index, { targetRowsMax: value ?? null })} style={{ width: 76 }} /></span> },
          { title: '每行数量', key: 'quantity', width: 190, render: (_, rule, index) => <span className="inline-fields">
            <InputNumber<number> aria-label="稀有度数量下限" min={1} max={1000000} precision={0} value={rule.quantityMin} disabled={locked}
              onChange={value => editRarity(index, { quantityMin: value ?? null })} style={{ width: 76 }} />
            <span className="faint">—</span>
            <InputNumber<number> aria-label="稀有度数量上限" min={1} max={1000000} precision={0} value={rule.quantityMax} disabled={locked}
              onChange={value => editRarity(index, { quantityMax: value ?? null })} style={{ width: 76 }} /></span> },
          { title: '', key: 'remove', width: 54, fixed: 'right', render: (_, __, index) => <Button size="small" type="text" danger aria-label="删除稀有度规则" icon={<DeleteOutlined />}
            disabled={locked} onClick={() => remove('rarityRules', index)} /> },
        ]} />
    </Panel>
    <Panel title="价格覆盖（可选）" count={draft.priceRules.length} label="价格覆盖" tools={<Button size="small" icon={<PlusOutlined />} disabled={locked || draft.priceRules.length >= 100}
      onClick={addPrice}>添加覆盖</Button>}>
      <span className="faint small">按分类或稀有度覆盖价格基准与随机浮动；分类和稀有度都留空表示所有物品。单物品覆盖优先于这里。</span>
      <Table<AuctionRestockPriceRule> size="small" rowKey={(rule, index) => `price-${rule.category ?? '*'}-${rule.rarity ?? '*'}-${index}`} dataSource={draft.priceRules} pagination={false}
        scroll={{ x: 820 }} locale={{ emptyText: '没有价格覆盖' }} columns={[
          { title: '分类', key: 'category', width: 140, render: (_, rule, index) => <Select size="small" aria-label="价格例外分类" allowClear placeholder="全部" value={rule.category ?? undefined}
            disabled={locked} options={nonGoldCategories.map(([value, label]) => ({ value, label }))}
            onChange={value => editPrice(index, { category: (value as AuctionRestockCategory | undefined) ?? null })} /> },
          { title: '稀有度', key: 'rarity', width: 140, render: (_, rule, index) => <Select size="small" aria-label="价格例外稀有度" allowClear placeholder="全部" value={rule.rarity ?? undefined}
            disabled={locked} options={rarityOptions} onChange={value => editPrice(index, { rarity: value ?? null })} /> },
          { title: '价格基准 / 随机浮动', key: 'percent', render: (_, rule, index) => percentFields(rule, patch => editPrice(index, {
            priceMultiplierPercent: patch.priceMultiplierPercent ?? rule.priceMultiplierPercent,
            priceRandomMinPercent: patch.priceRandomMinPercent ?? rule.priceRandomMinPercent,
            priceRandomMaxPercent: patch.priceRandomMaxPercent ?? rule.priceRandomMaxPercent,
          }), locked, '价格例外') },
          { title: '', key: 'remove', width: 54, fixed: 'right', render: (_, __, index) => <Button size="small" type="text" danger aria-label="删除价格规则" icon={<DeleteOutlined />}
            disabled={locked} onClick={() => remove('priceRules', index)} /> },
        ]} />
    </Panel>
    <Panel title="单物品覆盖（可选）" count={draft.itemRules.length} label="单物品覆盖" tools={<Button size="small" icon={<PlusOutlined />} disabled={locked || draft.itemRules.length >= 100}
      onClick={() => setPicker('rule')}>添加物品覆盖</Button>}>
      <span className="faint small">只作用于物品拍卖（金币寄售请用上方金币规则）。“允许”会让本来被分类、稀有度或等级范围排除的物品强制上架；“禁止”会排除它。目标行数、数量和价格留空则跟随更大的规则。</span>
      <Table<AuctionRestockItemRule> size="small" rowKey={(rule, index) => `item-${rule.itemId}-${index}`} dataSource={draft.itemRules} pagination={false}
        scroll={{ x: 1500 }} locale={{ emptyText: '没有单物品覆盖' }} columns={[
          { title: '物品', key: 'item', width: 220, fixed: 'left', render: (_, rule) => {
            const details = ruleDetails.details[rule.itemId]; const brief = briefOf(details);
            return <span className="inline-fields"><ItemIcon itemId={rule.itemId} brief={brief} size="sm" /><ItemName itemId={rule.itemId} brief={brief} /></span>;
          } },
          { title: '启用', key: 'enabled', width: 110, render: (_, rule, index) => <Select size="small" aria-label="单物品启用" value={rule.enabled === null ? 'inherit' : rule.enabled ? 'allow' : 'deny'}
            disabled={locked} options={[{ value: 'inherit', label: '跟随范围' }, { value: 'allow', label: '允许' }, { value: 'deny', label: '禁止' }]}
            onChange={value => editItem(index, { enabled: value === 'inherit' ? null : value === 'allow' })} /> },
          { title: '目标行数', key: 'rows', width: 190, render: (_, rule, index) => <span className="inline-fields">
            <InputNumber<number> aria-label="单物品目标行数下限" min={0} max={10000} precision={0} value={rule.targetRowsMin} disabled={locked}
              onChange={value => editItem(index, { targetRowsMin: value ?? null })} style={{ width: 76 }} />
            <span className="faint">—</span>
            <InputNumber<number> aria-label="单物品目标行数上限" min={0} max={10000} precision={0} value={rule.targetRowsMax} disabled={locked}
              onChange={value => editItem(index, { targetRowsMax: value ?? null })} style={{ width: 76 }} /></span> },
          { title: '每行数量', key: 'quantity', width: 190, render: (_, rule, index) => <span className="inline-fields">
            <InputNumber<number> aria-label="单物品数量下限" min={1} max={1000000} precision={0} value={rule.quantityMin} disabled={locked}
              onChange={value => editItem(index, { quantityMin: value ?? null })} style={{ width: 76 }} />
            <span className="faint">—</span>
            <InputNumber<number> aria-label="单物品数量上限" min={1} max={1000000} precision={0} value={rule.quantityMax} disabled={locked}
              onChange={value => editItem(index, { quantityMax: value ?? null })} style={{ width: 76 }} /></span> },
          { title: '价格基准 / 随机浮动', key: 'percent', width: 300, render: (_, rule, index) => percentFields(rule, patch => editItem(index, patch), locked, '单物品') },
          { title: '', key: 'remove', width: 54, fixed: 'right', render: (_, __, index) => <Button size="small" type="text" danger aria-label="删除单物品规则" icon={<DeleteOutlined />}
            disabled={locked} onClick={() => remove('itemRules', index)} /> },
        ]} />
    </Panel>
    <Panel title="立即操作" label="立即操作">
      <span className="faint small">立即补货使用已保存的预设，补齐窗口外的缺口；立即下架只删除系统补货的假人卖家挂牌，不碰玩家自己的挂牌。下架后如果该分类仍启用，下次自动补货会重新上架。</span>
      <div className="grid g-2" style={{ marginTop: 12 }}>
        <div>
          <Popconfirm title="立即补货？" description="按已保存的预设补足目标行数，马上写入在售列表。未保存的修改不会生效。" okText="立即补货" cancelText="取消"
            onConfirm={() => void restock()}>
            <Button type="primary" aria-label="立即补货" icon={<ThunderboltOutlined />} loading={restocking} disabled={locked || dirty || !!error}>立即补货</Button>
          </Popconfirm>
          <Button aria-label="保存并立即补货" icon={<ThunderboltOutlined />} loading={busy || restocking} disabled={locked || !!error || !dirty}
            onClick={() => void saveAndRestock()} style={{ marginInlineStart: 8 }}>保存并立即补货</Button>
          {dirty && <span className="faint small" style={{ marginInlineStart: 8 }}>先保存预设再补货</span>}
        </div>
        <div className="grid" style={{ gap: 8 }}>
          <div className="inline-fields">
            <Select aria-label="下架分类" value={delistCategory} disabled={locked} style={{ width: 130 }} options={[{ value: 'All', label: '全部分类' },
              ...auctionCategories.map(([value, label]) => ({ value, label }))]}
              onChange={value => { setDelistCategory(value as DelistCategory); if (value === 'Gold') setDelistRarity(null); }} />
            <Select aria-label="下架稀有度" allowClear placeholder="全部稀有度" value={delistRarity ?? undefined} disabled={locked || delistCategory === 'Gold'} style={{ width: 150 }}
              options={rarityOptions} onChange={value => setDelistRarity(value ?? null)} />
            <Button size="small" icon={<PlusOutlined />} disabled={locked || delistCategory === 'Gold'} onClick={() => setPicker('delist')}>指定物品</Button>
          </div>
          {delistItems.length > 0 && <div className="inline-fields">
            {delistItems.map(itemId => <Tag key={itemId} closable={!locked} onClose={() => setDelistItems(old => old.filter(id => id !== itemId))}>
              {delistDetails.details[itemId]?.item.name ?? `物品 ${itemId}`}</Tag>)}
          </div>}
          <div>
            <Popconfirm title={delistCategory === 'All' && delistRarity === null && delistItems.length === 0 ? '下架全部系统补货挂牌？' : '按当前条件下架系统补货挂牌？'}
              description="只删除假人卖家的在售记录和托管材料；玩家自己的挂牌不受影响。" okText="立即下架" okButtonProps={{ danger: true }} cancelText="取消"
              onConfirm={() => void delist()}>
              <Button danger aria-label="立即下架" icon={<DeleteOutlined />} loading={delisting} disabled={locked}>立即下架</Button>
            </Popconfirm>
            <span className="faint small" style={{ marginInlineStart: 8 }}>当前条件：{delistCategory === 'All' ? '全部分类' : categoryName(delistCategory)}
              {delistCategory !== 'Gold' && (delistRarity === null ? ' · 全部稀有度' : ` · ${rarityNames[delistRarity]}`)}
              {delistItems.length > 0 ? ` · ${delistItems.length} 个指定物品` : ''}</span>
          </div>
        </div>
      </div>
    </Panel>
    {picker && <Drawer open size={760} title={picker === 'rule' ? '添加单物品覆盖' : '指定要下架的物品'} onClose={() => setPicker(undefined)} destroyOnHidden>
      <ItemSearch purpose="initialization" requireQuery onExpired={onExpired} onDenied={onDenied}
        emptyText={({ busy: readingItems, error }) => readingItems ? '正在检索…' : error ? '目录读取失败' : '没有符合条件的物品'}
        action={entry => <Button size="small" type="primary" onClick={() => {
          if (picker === 'rule') {
            if (draft.itemRules.some(rule => rule.itemId === entry.itemId)) noti.warning('这件物品已经有单物品覆盖');
            else addItemRule(entry.itemId);
            setPicker(undefined);
          } else { setDelistItems(old => old.includes(entry.itemId) ? old : [...old, entry.itemId]); setPicker(undefined); }
        }}>{picker === 'rule' ? '加入例外' : '加入下架'}</Button>} />
    </Drawer>}
  </div>;
}
