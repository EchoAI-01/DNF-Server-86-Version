import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, ApiError, type Identity, type Permission } from './api';
import type { PlayerPortalSettings } from './playerApi';
import { renderApp } from './test-utils';
vi.mock('./api', async original => ({ ...await original<typeof import('./api')>(), api: vi.fn() }));
const mocked = vi.mocked(api);
const all: Permission[] = ['QueryPlayers', 'SendMail', 'GrantCera', 'ViewAudit'];
const zero = { ceraPerGrant: 0, ceraPerDay: 0, tokenCeraPerGrant: 0, tokenCeraPerDay: 0, mailGoldPerMail: 0, mailsPerDay: 0 };
let identity: Identity;
let settings: PlayerPortalSettings;
let save: (payload: PlayerPortalSettings) => PlayerPortalSettings;
const sessions = [{ accountId: 1, loginName: 'player01', createdAt: '2026-11-13T01:00:00Z', expiresAt: '2026-11-13T09:00:00Z' },
  { accountId: 2, loginName: 'player02', createdAt: '2026-11-13T02:00:00Z', expiresAt: '2026-11-13T10:00:00Z' }];
beforeEach(() => {
  identity = { id: 1, loginName: '管理员甲', permissions: all, expiresAt: '2030-01-01T00:00:00Z' };
  settings = { enabled: true, goldEnabled: true, ceraEnabled: true, mailEnabled: true, limits: { ...zero },
    itemPolicy: { equipment: false, material: true, consumable: true, quest: true, other: true, mall: false, overrides: [] }, revision: 3 };
  save = payload => ({ ...payload, revision: payload.revision + 1 });
  mocked.mockImplementation(async (path, payload) => {
    if (path === 'auth/status') return { initialized: true };
    if (path === 'auth/session') return identity;
    if (path === 'player-portal/settings') { if (payload) settings = save(structuredClone(payload as PlayerPortalSettings)); return structuredClone(settings); }
    if (path === 'player-portal/sessions') return sessions;
    if (path === 'player-portal/sessions/kick') return { kicked: 1 };
    if (path === 'player-portal/sessions/kick-all') return { kicked: 2 };
    if (path === 'mail/items/3' || path === 'mail/items/4')
      return { item: { itemId: Number(path.split('/').pop()), name: '辅助装备任务完成券', category: 'quest', equipmentType: null, level: null, rarity: null },
        kind: 'stackable', defaultSealed: false, durability: 0, equipment: null, stackLimit: 1000 };
    return undefined;
  });
});
const posts = () => mocked.mock.calls.filter(([path, payload]) => path === 'player-portal/settings' && payload).map(([, payload]) => payload);
const saveButton = () => screen.getByRole('button', { name: /保\s*存/ }) as HTMLButtonElement;
async function open() { renderApp('/player-portal'); await screen.findByText('player01'); await waitFor(() => expect(screen.getByRole('switch', { name: '玩家后台' })).toBeTruthy()); }

describe('管理员「玩家后台」页', () => {
  it('只对全部权限管理员可见', async () => {
    identity = { ...identity, permissions: ['QueryPlayers', 'SendMail', 'GrantCera'] };
    renderApp('/');
    const nav = await screen.findByRole('navigation', { name: '主导航' });
    expect(within(nav).queryByText('玩家后台')).toBeNull();
    expect(mocked.mock.calls.some(([path]) => String(path).startsWith('player-portal'))).toBe(false);
  });
  it('切换总开关即提交：限额取已保存的值，不带未保存的草稿', async () => {
    await open();
    fireEvent.change(screen.getByLabelText('点券每日'), { target: { value: '1500' } });
    fireEvent.click(screen.getByRole('switch', { name: '玩家后台' }));
    await waitFor(() => expect(posts()).toHaveLength(1));
    const itemPolicy = { equipment: false, material: true, consumable: true, quest: true, other: true, mall: false, overrides: [] };
    expect(posts()[0]).toEqual({ enabled: false, goldEnabled: true, ceraEnabled: true, mailEnabled: true, limits: zero, itemPolicy, revision: 3 });
    await waitFor(() => expect(screen.getByRole('switch', { name: '玩家后台' }).getAttribute('aria-checked')).toBe('false'));
    fireEvent.click(screen.getByRole('switch', { name: '加点券' }));
    await waitFor(() => expect(posts()).toHaveLength(2));
    expect(posts()[1]).toEqual({ enabled: false, goldEnabled: true, ceraEnabled: false, mailEnabled: true, limits: zero, itemPolicy, revision: 4 });
  });
  it('发金币开关切换即提交', async () => {
    await open();
    fireEvent.click(screen.getByRole('switch', { name: '发金币' }));
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(posts()[0]).toMatchObject({ goldEnabled: false, revision: 3 });
  });
  it('保存限额带草稿与读到的版本', async () => {
    await open();
    expect(saveButton().disabled).toBe(true);
    fireEvent.change(screen.getByLabelText('点券每日'), { target: { value: '1500' } });
    await waitFor(() => expect(saveButton().disabled).toBe(false));
    fireEvent.click(saveButton());
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(posts()[0]).toEqual({ enabled: true, goldEnabled: true, ceraEnabled: true, mailEnabled: true, limits: { ...zero, ceraPerDay: 1500 },
      itemPolicy: { equipment: false, material: true, consumable: true, quest: true, other: true, mall: false, overrides: [] }, revision: 3 });
    expect(await screen.findByText('已保存')).toBeTruthy();
  });
  it.each([[409, '设置已被修改'], [500, '结果未确认']])('保存返回 %s 时锁定写入，重新读取后解锁', async (status, title) => {
    save = () => { throw new ApiError(status, status === 409 ? '设置已被其他管理员修改。' : '玩家后台设置保存或读取失败，请重新读取确认当前生效设置。'); };
    await open();
    fireEvent.change(screen.getByLabelText('邮件每日封数'), { target: { value: '3' } }); fireEvent.focusOut(screen.getByLabelText('邮件每日封数'));
    await waitFor(() => expect(saveButton().disabled).toBe(false));
    fireEvent.click(saveButton());
    const banner = (await screen.findByText(title)).closest('.banner') as HTMLElement;
    expect(saveButton().disabled).toBe(true);
    expect((screen.getByRole('switch', { name: '玩家后台' }) as HTMLButtonElement).disabled).toBe(true);
    settings = { ...settings, revision: 9, limits: { ...zero, mailsPerDay: 5 } };
    fireEvent.click(within(banner).getByRole('button', { name: /重新读取/ }));
    await waitFor(() => expect(screen.queryByText(title)).toBeNull());
    await waitFor(() => expect((screen.getByLabelText('邮件每日封数') as HTMLInputElement).value).toBe('5'));
    expect((screen.getByRole('switch', { name: '玩家后台' }) as HTMLButtonElement).disabled).toBe(false);
  });
  it('单物品上限即时保存且保留允许状态', async () => {
    settings.itemPolicy.overrides = [{ itemId: 3, allowed: true, maxPerMail: null }];
    await open();
    // 留空的输入框显示物品自身的携带上限，填数值才写入规则。
    expect((screen.getByLabelText('单次上限 3') as HTMLInputElement).placeholder).toBe('1,000');
    fireEvent.change(screen.getByLabelText('单次上限 3'), { target: { value: '25' } });
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(posts()[0]).toMatchObject({ itemPolicy: { overrides: [{ itemId: 3, allowed: true, maxPerMail: 25 }] }, revision: 3 });
    // 清空上限回到跟随携带上限。
    fireEvent.change(screen.getByLabelText('单次上限 3'), { target: { value: '' } });
    await waitFor(() => expect(posts()).toHaveLength(2));
    expect(posts()[1]).toMatchObject({ itemPolicy: { overrides: [{ itemId: 3, allowed: true, maxPerMail: null }] }, revision: 4 });
  });
  it('上限高于携带上限时提示实际生效值', async () => {
    settings.itemPolicy.overrides = [{ itemId: 3, allowed: true, maxPerMail: 5000 }];
    await open();
    expect(await screen.findByText('生效 1,000')).toBeTruthy();
  });
  it('禁止自助领取把上限记为 0，只关闭玩家一侧', async () => {
    settings.itemPolicy.overrides = [{ itemId: 3, allowed: true, maxPerMail: 25 }];
    await open();
    fireEvent.click(screen.getByRole('switch', { name: '禁止自助领取 3' }));
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(posts()[0]).toMatchObject({ itemPolicy: { overrides: [{ itemId: 3, allowed: true, maxPerMail: 0 }] }, revision: 3 });
    // 禁止时上限不能再填数值；重新打开后回到跟随携带上限，允许状态不变。
    expect((screen.getByLabelText('单次上限 3') as HTMLInputElement).disabled).toBe(true);
    expect(screen.getByRole('switch', { name: '禁止自助领取 3' }).getAttribute('aria-checked')).toBe('true');
    fireEvent.click(screen.getByRole('switch', { name: '禁止自助领取 3' }));
    await waitFor(() => expect(posts()).toHaveLength(2));
    expect(posts()[1]).toMatchObject({ itemPolicy: { overrides: [{ itemId: 3, allowed: true, maxPerMail: null }] }, revision: 4 });
  });
  it('商城道具 / 时装礼包是玩家自助领取的独立开关', async () => {
    await open();
    fireEvent.click(screen.getByRole('switch', { name: '商城道具 / 时装礼包' }));
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(posts()[0]).toMatchObject({ itemPolicy: { mall: true }, revision: 3 });
  });
  it('同名道具显示为一行，单次上限一次改到全部同名牌', async () => {
    settings.itemPolicy.overrides = [
      { itemId: 3, allowed: true, maxPerMail: null },
      { itemId: 4, allowed: true, maxPerMail: null },
    ];
    await open();
    expect(await screen.findByText('（同名 2 件）')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('单次上限 3'), { target: { value: '25' } });
    await waitFor(() => expect(posts()).toHaveLength(1));
    expect(posts()[0]).toMatchObject({ itemPolicy: { overrides: [
      { itemId: 3, allowed: true, maxPerMail: 25 },
      { itemId: 4, allowed: true, maxPerMail: 25 },
    ] }, revision: 3 });
  });
  it('踢单个账号与全部踢下线', async () => {
    await open();
    fireEvent.click(screen.getByRole('button', { name: '踢下线 player01' }));
    await waitFor(() => expect(mocked).toHaveBeenCalledWith('player-portal/sessions/kick', { accountId: 1 }));
    expect(await screen.findByText('已踢下线 1 个会话')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /全部踢下线/ }));
    const pop = await screen.findByRole('tooltip');
    expect(within(pop).getByText('全部踢下线？')).toBeTruthy();
    expect(mocked.mock.calls.some(([path]) => path === 'player-portal/sessions/kick-all')).toBe(false);
    fireEvent.click(within(pop).getByRole('button', { name: /全部踢下线/ }));
    await waitFor(() => expect(mocked).toHaveBeenCalledWith('player-portal/sessions/kick-all', {}));
  });
});
