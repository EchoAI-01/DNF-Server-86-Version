import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { Modal } from 'antd';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, ApiError, type Identity } from './api';
import type { AuctionRestockConfiguration, AuctionRestockSettings } from './auctionApi';
import { renderApp } from './test-utils';

vi.mock('./api', async original => ({ ...await original<typeof import('./api')>(), api: vi.fn() }));
const mocked = vi.mocked(api);
const identity: Identity = { id: 1, loginName: '拍卖管理员', permissions: ['QueryPlayers', 'SendMail', 'GrantCera', 'ViewAudit'], expiresAt: '2030-01-01T00:00:00Z' };
const base: AuctionRestockConfiguration = {
  enabled: true, fullWindowStartHour: 4, fullWindowHours: 2, listingHours: 48, maxListingsPerSeller: 10,
  expiredCleanupMinutes: 1440, maxInsertPerRun: 0,
  equipment: { enabled: true, minimumRarity: 2, maximumRarity: 3, minimumLevel: 0, maximumLevel: 255, includeMagicSealed: true,
    normalToMagicPercent: 90, families: ['Weapon', 'Armor', 'Accessory', 'Title', 'SpecialEquipment'],
    targetRowsMin: 4, targetRowsMax: 8, priceMultiplierPercent: 100, priceRandomMinPercent: 78, priceRandomMaxPercent: 128 },
  material: { enabled: true, minimumRarity: 0, maximumRarity: 4, minimumLevel: 0, maximumLevel: 255, targetRowsMin: 8, targetRowsMax: 16,
    quantityMin: 100, quantityMax: 999, priceMultiplierPercent: 105, priceRandomMinPercent: 78, priceRandomMaxPercent: 128 },
  consumable: { enabled: true, minimumRarity: 0, maximumRarity: 4, minimumLevel: 0, maximumLevel: 255, targetRowsMin: 4, targetRowsMax: 8,
    quantityMin: 10, quantityMax: 100, priceMultiplierPercent: 105, priceRandomMinPercent: 78, priceRandomMaxPercent: 128 },
  gold: { enabled: true, targetRowsPerTier: 100, referenceCeraPerMillion: 100, priceMinPercent: 94, priceMaxPercent: 108 },
  rarityRules: [{ category: 'Equipment', rarity: 2, enabled: true, targetRowsMin: 4, targetRowsMax: 4, quantityMin: null, quantityMax: null }],
  priceRules: [{ category: 'Equipment', rarity: 2, priceMultiplierPercent: 100, priceRandomMinPercent: 80, priceRandomMaxPercent: 120 }],
  itemRules: [{ itemId: 600, enabled: null, targetRowsMin: 12, targetRowsMax: 12, quantityMin: null, quantityMax: null,
    priceMultiplierPercent: null, priceRandomMinPercent: null, priceRandomMaxPercent: null }],
};
let settings: AuctionRestockSettings;
let saved: unknown[];
let delisted: unknown[];
let restocks: number;
afterEach(() => Modal.destroyAll());
const open = () => renderApp('/auction');
const details = (itemId: number) => ({ item: { itemId, name: `测试物品 ${itemId}`, category: 'material', equipmentType: null, level: 1, rarity: 2 },
  kind: 'stackable', defaultSealed: false, durability: 0, equipment: null });
beforeEach(() => {
  settings = { revision: 3, configuration: structuredClone(base), updatedAt: '2026-12-19T02:00:00Z', updatedBy: '拍卖管理员',
    summary: { activeEquipmentRows: 25480, activeStackableRows: 10906, activeGoldRows: 1700, activeBotSellers: 3809, largestSellerListingCount: 10 },
    catalog: { equipmentTemplates: 6200, materialTemplates: 3000, consumableTemplates: 1200, goldTiers: 17 } };
  saved = []; delisted = []; restocks = 0;
  mocked.mockImplementation(async (path, payload) => {
    if (path === 'auth/status') return { initialized: true };
    if (path === 'auth/session') return identity;
    if (path === 'auction/settings' && payload) {
      saved.push(payload);
      settings = { ...settings, revision: settings.revision + 1, configuration: structuredClone((payload as { configuration: AuctionRestockConfiguration }).configuration) };
      return structuredClone(settings);
    }
    if (path === 'auction/settings') return structuredClone(settings);
    if (path === 'auction/restock') {
      restocks++;
      settings = { ...settings, summary: { ...settings.summary, activeEquipmentRows: settings.summary.activeEquipmentRows + 1 } };
      return { removed: 2, inserted: 10, equipment: 4, material: 3, consumable: 2, gold: 1 };
    }
    if (path === 'auction/delist') { delisted.push(payload); return { removed: 5, inserted: 0, equipment: 0, material: 0, consumable: 0, gold: 0 }; }
    if (path.startsWith('initialization/items/')) return details(Number(path.slice('initialization/items/'.length)));
    if (path.startsWith('initialization/items?')) return { items: [{ itemId: 600, name: '测试物品 600', category: 'material', equipmentType: null, level: 1, rarity: 2 }], page: 1, pageSize: 30, hasMore: false };
    if (path === 'server-info' || path === 'items/icon-pack' || path === 'overview') return undefined;
    throw new Error('Unexpected request: ' + path);
  });
});
it('读取预设、展示在售摘要，修改运行参数后按当前版本保存', async () => {
  open();
  const live = await screen.findByRole('region', { name: '当前在售' });
  expect(within(live).getByText('25,480')).toBeTruthy();
  expect(within(live).getByText('10,906')).toBeTruthy();
  expect(within(live).getByText('1,700')).toBeTruthy();
  expect(within(live).getByText('3,809 个')).toBeTruthy();
  expect(screen.getByText(/版本 3/)).toBeTruthy();
  fireEvent.change(screen.getByLabelText('全量补货开始小时'), { target: { value: '5' } });
  expect(await screen.findByText('有未保存修改')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: '保存预设' }));
  await waitFor(() => expect(saved).toHaveLength(1));
  expect(saved[0]).toMatchObject({ revision: 3, configuration: { fullWindowStartHour: 5 } });
  await waitFor(() => expect(screen.queryByText('有未保存修改')).toBeNull());
  expect(screen.getByText(/版本 4/)).toBeTruthy();
}, 30_000);
it('立即补货使用已保存预设并刷新在售摘要', async () => {
  open();
  await screen.findByRole('region', { name: '当前在售' });
  fireEvent.click(screen.getByRole('button', { name: '立即补货' }));
  fireEvent.click((await screen.findAllByRole('button', { name: /立即补货/ })).at(-1)!);
  await waitFor(() => expect(restocks).toBe(1));
  expect(await screen.findByText(/补货完成：新增 10 条/)).toBeTruthy();
}, 30_000);
it('按分类立即下架系统补货挂牌，不传玩家条件', async () => {
  open();
  await screen.findByRole('region', { name: '当前在售' });
  fireEvent.mouseDown(screen.getByRole('combobox', { name: '下架分类' }));
  fireEvent.click((await screen.findAllByText('装备')).at(-1)!);
  fireEvent.click(screen.getByRole('button', { name: /立即下架/ }));
  fireEvent.click((await screen.findAllByRole('button', { name: /立即下架/ })).at(-1)!);
  await waitFor(() => expect(delisted).toHaveLength(1));
  expect(delisted[0]).toEqual({ category: 'Equipment', rarity: null, itemIds: null });
}, 30_000);
it('价格例外与单物品例外可以编辑后整体保存', async () => {
  open();
  await screen.findByRole('region', { name: '当前在售' });
  fireEvent.change(screen.getByLabelText('价格例外价格基准'), { target: { value: '150' } });
  fireEvent.change(screen.getByLabelText('单物品目标行数下限'), { target: { value: '20' } });
  fireEvent.change(screen.getByLabelText('单物品目标行数上限'), { target: { value: '20' } });
  fireEvent.click(screen.getByRole('button', { name: '保存预设' }));
  await waitFor(() => expect(saved).toHaveLength(1));
  const configuration = (saved[0] as { configuration: AuctionRestockConfiguration }).configuration;
  expect(configuration.priceRules[0].priceMultiplierPercent).toBe(150);
  expect(configuration.itemRules[0].targetRowsMin).toBe(20);
}, 30_000);
it('保存遇到版本冲突后锁定写入，重新读取后恢复', async () => {
  const original = mocked.getMockImplementation()!;
  mocked.mockImplementation(async (path, payload) => {
    if (path === 'auction/settings' && payload) throw new ApiError(409, '拍卖行预设已被其他管理员修改，请刷新后重试。');
    return original(path, payload);
  });
  open();
  await screen.findByRole('region', { name: '当前在售' });
  fireEvent.change(screen.getByLabelText('全量补货开始小时'), { target: { value: '6' } });
  fireEvent.click(screen.getByRole('button', { name: '保存预设' }));
  expect(await screen.findByText('请先重新读取生效预设')).toBeTruthy();
  expect((screen.getByRole('button', { name: '保存预设' }) as HTMLButtonElement).disabled).toBe(true);
  fireEvent.click(screen.getAllByRole('button', { name: /重新读取生效预设/ }).at(-1)!);
  await waitFor(() => expect(screen.queryByText('请先重新读取生效预设')).toBeNull());
  expect((screen.getByRole('button', { name: '保存预设' }) as HTMLButtonElement).disabled).toBe(true);
  expect(saved).toHaveLength(0);
}, 30_000);
it('缺少全权限时隐藏入口且直接访问不读取预设', async () => {
  const original = mocked.getMockImplementation()!;
  mocked.mockImplementation(async (path, payload) => path === 'auth/session' ? { ...identity, permissions: ['GrantCera'] } : original(path, payload));
  open();
  expect(await screen.findByText('没有访问此页面的权限')).toBeTruthy();
  expect(within(screen.getByRole('navigation', { name: '主导航' })).queryByText('拍卖行')).toBeNull();
  expect(mocked.mock.calls.some(([path]) => path === 'auction/settings')).toBe(false);
}, 30_000);
