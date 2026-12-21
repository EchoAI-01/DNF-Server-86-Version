import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { Modal } from 'antd';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, ApiError } from './api';
import type { MailGrantSettings } from './mail';
import { renderApp } from './test-utils';

vi.mock('./api', async original => ({ ...await original<typeof import('./api')>(), api: vi.fn() }));
const mocked = vi.mocked(api);
const identity = { id: 1, loginName: '运营甲', permissions: ['QueryPlayers', 'SendMail', 'GrantCera', 'ViewAudit'], expiresAt: '2030-01-01T00:00:00Z' };
let data: MailGrantSettings;
let conflict: boolean;
afterEach(() => Modal.destroyAll());
const open = () => renderApp('/mail-limits');
const writes = () => mocked.mock.calls.filter(([path, payload]) => path === 'mail/grant-limits' && payload).map(([, payload]) => payload);
const rowOf = (element: HTMLElement) => element.closest('tr') as HTMLElement;
beforeEach(() => {
  conflict = false;
  data = { revision: 5, items: [
    { itemId: 3, maximumCount: 10, effectiveMaximumCount: 10, equipment: false },
    { itemId: 3037, maximumCount: 5000, effectiveMaximumCount: 1000, equipment: false },
    { itemId: 27312, maximumCount: 50, effectiveMaximumCount: 50, equipment: true },
  ], updatedAt: '2026-12-22T01:00:00Z', updatedBy: '运营乙' };
  mocked.mockImplementation(async (path, payload) => {
    if (path === 'auth/status') return { initialized: true };
    if (path === 'auth/session') return identity;
    if (path === 'mail/grant-limits') {
      if (payload) {
        if (conflict) throw new ApiError(409, '发放上限已在另一页面改变，请重新读取后再保存。');
        const change = payload as { limits: { itemId: number; maximumCount: number }[] };
        data = { ...data, revision: data.revision + 1, updatedBy: '运营甲',
          items: change.limits.map(limit => ({ ...limit, effectiveMaximumCount: limit.maximumCount, equipment: false })) };
      }
      return structuredClone(data);
    }
    if (path === 'mail/items/3') return { item: { itemId: 3, name: '测试消耗品', category: 'consumable', equipmentType: null, level: 1, rarity: 1 },
      kind: 'stackable', defaultSealed: false, durability: 0, equipment: null, stackLimit: 1000 };
    if (path.startsWith('mail/items?')) return { items: [{ itemId: 7, name: '新限额药水', category: 'consumable', equipmentType: null, level: 1, rarity: 1 }], page: 1, pageSize: 30, hasMore: false };
    if (path === 'mail/items/7') return { item: { itemId: 7, name: '新限额药水', category: 'consumable', equipmentType: null, level: 1, rarity: 1 },
      kind: 'stackable', defaultSealed: false, durability: 0, equipment: null, stackLimit: 999 };
    if (path === 'server-info' || path === 'items/icon-pack' || path === 'overview') return undefined;
    throw new Error('Unexpected request: ' + path);
  });
});

it('列出配置上限与生效上限，并说明生效值为何更低', async () => {
  open();
  expect(await screen.findByText('测试消耗品')).toBeTruthy();
  expect(screen.getByText(/运营乙/)).toBeTruthy();
  expect(screen.getAllByText('受物品堆叠上限限制').length).toBe(1);
  expect(screen.getByText('每件占 1 格，每封最多 10 件')).toBeTruthy();
  expect(writes()).toHaveLength(0);
});

it('没有配置时说明默认上限，不发出写请求', async () => {
  data = { ...data, items: [], revision: 0, updatedBy: null, updatedAt: null };
  open();
  expect(await screen.findByText(/还没有配置限额/)).toBeTruthy();
  expect(screen.getByText(/尚未配置/)).toBeTruthy();
  expect(writes()).toHaveLength(0);
});

it('编辑一个上限后整份清单带原版本号提交，其它物品保持原值', async () => {
  open();
  fireEvent.click(within(rowOf(await screen.findByText('测试消耗品'))).getByRole('button', { name: /编\s*辑/ }));
  // Only the open editor has a number field, so the drawer itself needs no closer query.
  fireEvent.change(await screen.findByRole('spinbutton', { name: '单次发放上限' }), { target: { value: '20' } });
  expect(screen.getByText('编辑发放上限')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: /保存并生效/ }));
  await waitFor(() => expect(writes()).toHaveLength(1));
  expect(writes()[0]).toEqual({ expectedRevision: 5,
    limits: [{ itemId: 3037, maximumCount: 5000 }, { itemId: 27312, maximumCount: 50 }, { itemId: 3, maximumCount: 20 }] });
  expect(await screen.findByText(/发放上限已生效/)).toBeTruthy();
});

it('删除一行只提交剩下的清单', async () => {
  open();
  fireEvent.click(within(rowOf(await screen.findByText('测试消耗品'))).getByRole('button', { name: /删\s*除/ }));
  fireEvent.click(await screen.findByRole('button', { name: '删除限额' }));
  await waitFor(() => expect(writes()).toHaveLength(1));
  expect(writes()[0]).toEqual({ expectedRevision: 5, limits: [{ itemId: 3037, maximumCount: 5000 }, { itemId: 27312, maximumCount: 50 }] });
});

it('版本冲突时锁定写入，重新读取后才能继续', async () => {
  conflict = true;
  open();
  fireEvent.click(within(rowOf(await screen.findByText('测试消耗品'))).getByRole('button', { name: /删\s*除/ }));
  fireEvent.click(await screen.findByRole('button', { name: '删除限额' }));
  const reload = await screen.findByRole('button', { name: '重新读取生效限额' });
  expect((screen.getByRole('button', { name: /添加限额/ }) as HTMLButtonElement).disabled).toBe(true);
  expect(screen.getByText(/版本冲突或者结果没确认/)).toBeTruthy();
  conflict = false;
  fireEvent.click(reload);
  await waitFor(() => expect(screen.queryByText(/版本冲突或者结果没确认/)).toBeNull());
  expect(writes()).toHaveLength(1);
});

it('只对全部权限管理员可见', async () => {
  const limited = { ...identity, permissions: ['QueryPlayers', 'SendMail', 'GrantCera'] };
  mocked.mockImplementation(async path => {
    if (path === 'auth/status') return { initialized: true };
    if (path === 'auth/session') return limited;
    if (path === 'server-info' || path === 'items/icon-pack' || path === 'overview') return undefined;
    throw new Error('Unexpected request: ' + path);
  });
  open();
  const nav = await screen.findByRole('navigation', { name: '主导航' });
  expect(within(nav).queryByText('邮件发放限额')).toBeNull();
  expect(mocked.mock.calls.some(([path]) => String(path).startsWith('mail/grant-limits'))).toBe(false);
});
