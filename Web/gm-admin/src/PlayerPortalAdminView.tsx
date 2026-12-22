import { useEffect, useRef, useState } from 'react';
import { Button, InputNumber, Popconfirm, Switch, Table } from 'antd';
import { CloseOutlined, LockOutlined, ReloadOutlined } from '@ant-design/icons';
import { api, ApiError } from './api';
import { bjTime, nf, numberFormat } from './format';
import { ItemSearch } from './ItemSearch';
import { ItemIcon, ItemName, briefOf, useItemDetails } from './itemInfo';
import { useNotiBar } from './NotiBar';
import type { PlayerItemCategoryPolicy, PlayerItemPolicy, PlayerItemRule, PlayerLimits, PlayerPortalSessionEntry, PlayerPortalSettings } from './playerApi';
import { Banner, Field, PageHead, Panel, Pill } from './ui';

/* 玩家后台：开关/道具类型/单物品例外切换即提交（限额取已保存的值），限额点"保存"才提交；两者都带读到的 revision。
   冲突或结果未确认时锁定写入，重新读取后才能继续。 */
type Access = { onExpired: () => void; onDenied: () => void };
const limitFields: [keyof PlayerLimits, string][] = [['ceraPerGrant', '点券单次'], ['ceraPerDay', '点券每日'], ['tokenCeraPerGrant', '代币券单次'],
  ['tokenCeraPerDay', '代币券每日'], ['mailGoldPerMail', '邮件金币单封'], ['mailsPerDay', '邮件每日封数']];
const categoryFields: [keyof PlayerItemCategoryPolicy, string][] = [['equipment', '装备'], ['material', '材料'], ['consumable', '消耗品'],
  ['quest', '任务物品'], ['other', '其他'], ['mall', '商城道具 / 时装礼包']];
type Draft = Record<keyof PlayerLimits, number | null>;
type Switches = Pick<PlayerPortalSettings, 'enabled' | 'goldEnabled' | 'ceraEnabled' | 'mailEnabled'>;

export function PlayerPortalAdminView({ onExpired, onDenied }: Access) {
  const noti = useNotiBar();
  const [settings, setSettings] = useState<PlayerPortalSettings>();
  const [draft, setDraft] = useState<Draft>();
  const [sessions, setSessions] = useState<PlayerPortalSessionEntry[]>();
  const [lock, setLock] = useState<'conflict' | 'unknown'>();
  const [busy, setBusy] = useState(false); const [reading, setReading] = useState(false); const [kicking, setKicking] = useState(false);
  const alive = useRef(true); const writing = useRef(false);
  useEffect(() => { alive.current = true; void reload(); return () => { alive.current = false; }; }, []);
  const ruleIds = settings ? settings.itemPolicy.overrides.map(rule => rule.itemId) : [];
  const itemDetails = useItemDetails('mail', ruleIds, { onExpired, onDenied });
  function routed(failure: unknown) {
    if (failure instanceof ApiError && failure.status === 401) { onExpired(); return true; }
    if (failure instanceof ApiError && failure.status === 403) { onDenied(); return true; }
    return false;
  }
  async function readSessions() {
    try { const value = await api<PlayerPortalSessionEntry[]>('player-portal/sessions'); if (alive.current) setSessions(value); }
    catch (failure) { if (alive.current && !routed(failure)) noti.failure(failure, 'player-portal-sessions'); }
  }
  async function reload() {
    setReading(true);
    try {
      const value = await api<PlayerPortalSettings>('player-portal/settings');
      if (!alive.current) return;
      // A zero cap is what the retired "forbid" switch wrote; it means the item is closed to self-service.
      const overrides = value.itemPolicy.overrides.map(rule => rule.maxPerMail === 0 ? { ...rule, allowed: false, maxPerMail: null } : rule);
      setSettings({ ...value, itemPolicy: { ...value.itemPolicy, overrides } }); setDraft({ ...value.limits }); setLock(undefined);
    } catch (failure) { if (alive.current && !routed(failure)) noti.failure(failure, 'player-portal-settings'); }
    finally { if (alive.current) setReading(false); }
    await readSessions();
  }
  async function save(switches: Switches, limits: PlayerLimits, itemPolicy: PlayerItemPolicy, fromDraft: boolean) {
    if (!settings || writing.current || lock) return;
    writing.current = true; setBusy(true);
    try {
      const value = await api<PlayerPortalSettings>('player-portal/settings', { ...switches, limits, itemPolicy, revision: settings.revision });
      if (!alive.current) return;
      setSettings(value);
      if (fromDraft) { setDraft({ ...value.limits }); noti.success('已保存'); }
      if (settings.enabled && !value.enabled) void readSessions();
    } catch (failure) {
      if (!alive.current || routed(failure)) return;
      if (failure instanceof ApiError && failure.status === 409) setLock('conflict');
      else if (!(failure instanceof ApiError) || failure.status >= 500) { setLock('unknown'); noti.failure(failure); }
      else noti.failure(failure);
    } finally { writing.current = false; if (alive.current) setBusy(false); }
  }
  async function kick(accountId: number | null) {
    setKicking(true);
    try {
      const value = await api<{ kicked: number }>(accountId === null ? 'player-portal/sessions/kick-all' : 'player-portal/sessions/kick', accountId === null ? {} : { accountId });
      if (!alive.current) return;
      noti.success(`已踢下线 ${value.kicked} 个会话`);
      await readSessions();
    } catch (failure) { if (alive.current && !routed(failure)) noti.failure(failure); }
    finally { if (alive.current) setKicking(false); }
  }
  const locked = !!lock || busy || !settings;
  const valid = !!draft && limitFields.every(([key]) => draft[key] !== null);
  const dirty = !!draft && !!settings && limitFields.some(([key]) => draft[key] !== settings.limits[key]);
  const switchesOf = (value: PlayerPortalSettings): Switches => ({ enabled: value.enabled, goldEnabled: value.goldEnabled, ceraEnabled: value.ceraEnabled, mailEnabled: value.mailEnabled });
  const toggle = (patch: Partial<Switches>) => settings && void save({ ...switchesOf(settings), ...patch }, settings.limits, settings.itemPolicy, false);
  const toggleCategory = (key: keyof PlayerItemCategoryPolicy, on: boolean) => {
    if (!settings) return;
    const itemPolicy: PlayerItemPolicy = { ...settings.itemPolicy, [key]: on };
    void save(switchesOf(settings), settings.limits, itemPolicy, false);
  };
  const setRules = (itemIds: number[], allowed: boolean) => {
    if (!settings || locked) return;
    const ids = new Set(itemIds);
    const overrides = [
      ...settings.itemPolicy.overrides.filter(rule => !ids.has(rule.itemId)),
      // A forbidden item has nothing left to cap: the cap speaks only to a player's claim, which the switch already closes.
    ...itemIds.map(itemId => ({ itemId, allowed, maxPerMail: allowed ? ruleOf(itemId)?.maxPerMail ?? null : null })),
    ].sort((left, right) => left.itemId - right.itemId);
    void save(switchesOf(settings), settings.limits, { ...settings.itemPolicy, overrides }, false);
  };
  const setLimits = (itemIds: number[], maxPerMail: number | null) => {
    if (!settings || locked) return;
    const ids = new Set(itemIds);
    const overrides = settings.itemPolicy.overrides.map(rule => ids.has(rule.itemId) ? { ...rule, maxPerMail } : rule);
    void save(switchesOf(settings), settings.limits, { ...settings.itemPolicy, overrides }, false);
  };
  const removeRules = (itemIds: number[]) => {
    if (!settings || locked) return;
    const ids = new Set(itemIds);
    const overrides = settings.itemPolicy.overrides.filter(rule => !ids.has(rule.itemId));
    void save(switchesOf(settings), settings.limits, { ...settings.itemPolicy, overrides }, false);
  };
  const ruleOf = (itemId: number) => settings?.itemPolicy.overrides.find(rule => rule.itemId === itemId);
  /** What one attachment of the item holds; zero when the item has no carry limit of its own. */
  const carryLimitOf = (itemId: number) => itemDetails.details[itemId]?.stackLimit ?? 0;
  /** The same as text, shown where a cap is left empty. */
  const carryOf = (itemId: number) => { const limit = carryLimitOf(itemId); return limit > 0 ? nf(limit) : '不限'; };
  // The archive ships many equivalent variants under one display name (e.g. quest-clear coupons). The rule
  // editor shows them as one row so a disable or a cap applies to every variant in a single action.
  const ruleGroups = (() => {
    if (!settings) return [];
    const groups = new Map<string, PlayerItemRule[]>();
    for (const rule of settings.itemPolicy.overrides) {
      const name = itemDetails.details[rule.itemId]?.item.name ?? `#${rule.itemId}`;
      groups.set(name, [...(groups.get(name) ?? []), rule]);
    }
    return [...groups.entries()].map(([name, rules]) => ({
      name, rules, ids: rules.map(rule => rule.itemId),
      allowed: rules.every(rule => rule.allowed) ? true : rules.every(rule => !rule.allowed) ? false : null,
      maxPerMail: rules.every(rule => (rule.maxPerMail ?? null) === (rules[0].maxPerMail ?? null)) ? rules[0].maxPerMail : undefined,
    }));
  })();
  const switchRow = (name: string, value: boolean | undefined, onChange: (on: boolean) => void, kind: 'master' | 'sub') =>
    <div key={name} className={`sw-row ${kind} ${kind === 'sub' && settings && !settings.enabled ? 'muted' : ''}`}><span className="name">{name}</span>
      <Switch aria-label={name} checked={!!value} disabled={locked} loading={busy && !!settings} onChange={onChange} /></div>;
  return <div className="page">
    <PageHead title="玩家后台"><Button size="small" icon={<ReloadOutlined />} loading={reading} disabled={busy} onClick={() => void reload()}>重新读取</Button></PageHead>
    {lock && <Banner kind="crit" icon={<LockOutlined />} title={lock === 'conflict' ? '设置已被修改' : '结果未确认'}
      actions={<Button size="small" danger loading={reading} onClick={() => void reload()}>重新读取</Button>} />}
    <div className="grid g-2">
      <div className="grid">
        <section className="panel" aria-label="开关">
          {switchRow('玩家后台', settings?.enabled, on => toggle({ enabled: on }), 'master')}
          {switchRow('加点券', settings?.ceraEnabled, on => toggle({ ceraEnabled: on }), 'sub')}
          {switchRow('发金币', settings?.goldEnabled, on => toggle({ goldEnabled: on }), 'sub')}
          {switchRow('发邮件', settings?.mailEnabled, on => toggle({ mailEnabled: on }), 'sub')}
        </section>
        <Panel title="可发放道具类型" label="可发放道具类型" flush>
          <div style={{ padding: '10px 14px 0' }}><span className="faint small">“商城道具 / 时装礼包”按商城目录单独识别，开启后玩家可以自助领取；这里的“消耗品”只控制普通消耗品。</span></div>
          {categoryFields.map(([key, label]) => switchRow(label, settings?.itemPolicy[key], on => toggleCategory(key, on), 'sub'))}
        </Panel>
        <Panel title="限额" count="0 = 不限" foot={<><span className="grow" />
          <Button type="primary" disabled={locked || !dirty || !valid} loading={busy} onClick={() => settings && draft && void save(switchesOf(settings), draft as PlayerLimits, settings.itemPolicy, true)}>保存</Button></>}>
          <div className="fgrid">{limitFields.map(([key, label]) => <Field key={key} label={label} htmlFor={`limit-${key}`}>
            <InputNumber<number> id={`limit-${key}`} min={0} max={2147483647} precision={0} style={{ width: '100%' }} disabled={locked} {...numberFormat}
              value={draft?.[key] ?? null} onChange={value => setDraft(old => old && { ...old, [key]: value })} /></Field>)}</div>
        </Panel>
        <Panel title="单物品规则" count={settings ? ruleGroups.length : ''}>
          <div className="grid">
            <span className="faint small">“允许 / 禁止”只管玩家在玩家后台自助领取，设置后覆盖上方分类开关。“单次上限”留空就跟随物品自身的携带上限（一个附件就是一堆；账号共享材料和装备没有携带上限，装备另受每封 10 个附件限制），填数值则只收紧玩家的单次领取。GM 写邮件不受单物品规则约束，始终按携带上限发放；已禁止的物品无需再填上限。</span>
            {settings && settings.itemPolicy.overrides.length > 0 && <div className="att-list" aria-label="单物品规则列表">
              {ruleGroups.map(group => {
                const first = group.rules[0]; const details = itemDetails.details[first.itemId]; const brief = briefOf(details);
                const carry = carryOf(first.itemId);
                return <div className="p-att rule-row" key={group.name}>
                  <ItemIcon itemId={first.itemId} brief={brief} size="sm" />
                  <div className="nm"><ItemName itemId={first.itemId} brief={brief} showId={group.ids.length === 1} />
                    {group.ids.length > 1 && <span className="faint small">（同名 {group.ids.length} 件）</span>}
                    <Pill kind={group.allowed === null ? 'idle' : group.allowed ? 'ok' : 'crit'}>{group.allowed === null ? '混合' : group.allowed ? '单独允许' : '单独禁止'}</Pill></div>
                  <span className="inline-fields">
                    {/* A forbidden item has no cap to set: the player cannot claim any of it, and a GM never reads the cap. */}
                    {group.allowed === false
                      ? <>
                        <span className="faint small">已禁止自助领取</span>
                        <Button size="small" disabled={locked} aria-label={`重新允许物品 ${first.itemId}`}
                          onClick={() => setRules(group.ids, true)}>允许</Button>
                      </>
                      : <>
                        <span className="faint small">单次上限</span>
                        <InputNumber<number> aria-label={`单次上限 ${first.itemId}`} min={1} max={2147483647} precision={0} style={{ width: 104 }} disabled={locked}
                          placeholder={carry} value={group.maxPerMail ?? undefined}
                          onChange={value => setLimits(group.ids, value ?? null)} />
                        {/* A cap above the item's carry limit still stops at one attachment, so the page says what really goes out. */}
                        {group.maxPerMail !== undefined && group.maxPerMail !== null && carryLimitOf(first.itemId) > 0 && group.maxPerMail > carryLimitOf(first.itemId)
                          ? <span className="faint small">生效 {carry}</span> : null}
                      </>}
                  </span>
                  <Button size="small" type="text" danger aria-label={`移除物品规则 ${first.itemId}`} icon={<CloseOutlined />} disabled={locked}
                    onClick={() => removeRules(group.ids)} />
                </div>;
              })}
            </div>}
            {settings && <div className="item-search" aria-label="添加单物品规则">
              <ItemSearch purpose="mail" requireQuery groupByName onExpired={onExpired} onDenied={onDenied}
                emptyText={({ busy: reading, error }) => reading ? '' : error ? '目录读取失败' : '没有符合条件的物品'}
                tags={entry => { const rules = (entry.groupItemIds ?? [entry.itemId]).map(ruleOf);
                  const all = rules.every(rule => rule?.allowed === true); const none = rules.every(rule => rule?.allowed === false);
                  return rules.some(Boolean) ? <Pill kind={all ? 'ok' : none ? 'crit' : 'idle'}>{all ? '单独允许' : none ? '单独禁止' : '部分覆盖'}</Pill> : null; }}
                action={entry => { const ids = entry.groupItemIds?.length ? entry.groupItemIds : [entry.itemId];
                  const rules = ids.map(ruleOf); const allAllowed = rules.every(rule => rule?.allowed === true); const allDenied = rules.every(rule => rule?.allowed === false);
                  const label = ids.length > 1 ? `（${ids.length} 件同名）` : '';
                  return <span style={{ display: 'inline-flex', gap: 4 }}>
                    <Button size="small" type={allAllowed ? 'primary' : 'default'} disabled={locked} aria-label={`允许物品 ${entry.itemId}`}
                      onClick={() => setRules(ids, true)}>{ids.length > 1 ? '全部允许' : '允许'}{label}</Button>
                    <Button size="small" danger type={allDenied ? 'primary' : 'default'} disabled={locked} aria-label={`禁止物品 ${entry.itemId}`}
                      onClick={() => setRules(ids, false)}>{ids.length > 1 ? '全部禁止' : '禁止'}{label}</Button>
                  </span>; }} />
            </div>}
          </div>
        </Panel>
      </div>
      <Panel title="在线会话" count={sessions?.length ?? ''} flush tools={<>
        <Button size="small" type="text" aria-label="刷新会话" icon={<ReloadOutlined />} onClick={() => void readSessions()} />
        <Popconfirm title="全部踢下线？" okText="全部踢下线" cancelText="取消" okButtonProps={{ danger: true }} onConfirm={() => kick(null)}>
          <Button size="small" danger disabled={kicking || !sessions?.length}>全部踢下线</Button></Popconfirm></>}>
        <Table<PlayerPortalSessionEntry> size="small" rowKey="accountId" dataSource={sessions ?? []} loading={sessions === undefined} pagination={false} scroll={{ x: 460 }}
          locale={{ emptyText: '无' }} columns={[
            { title: '账号', key: 'account', render: (_, r) => <span><span className="mono">{r.loginName}</span> <span className="id">{r.accountId}</span></span> },
            { title: '登录于', dataIndex: 'createdAt', render: v => <span className="mono small">{bjTime(v)}</span> },
            { title: '到期', dataIndex: 'expiresAt', render: v => <span className="mono small">{bjTime(v)}</span> },
            { title: '', key: 'kick', align: 'right', render: (_, r) => <Button size="small" disabled={kicking} aria-label={`踢下线 ${r.loginName}`} onClick={() => void kick(r.accountId)}>踢下线</Button> },
          ]} />
      </Panel>
    </div>
  </div>;
}
