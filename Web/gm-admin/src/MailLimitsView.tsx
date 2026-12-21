import { useState } from 'react';
import { Button, Drawer, InputNumber, Popconfirm, Table } from 'antd';
import { PlusOutlined, ReloadOutlined } from '@ant-design/icons';
import { api, ApiError } from './api';
import { bjTime, nf, numberFormat } from './format';
import { briefOf, ItemIcon, ItemName, useItemDetails } from './itemInfo';
import { ItemPicker } from './ItemPicker';
import type { ItemCatalogDetails } from './items';
import type { MailGrantLimit, MailGrantLimitReport, MailGrantSettings } from './mail';
import { useNotiBar } from './NotiBar';
import { useConfirmLeave, useGmAction } from './useGmAction';
import { useGmRead } from './useGmRead';
import { LockBanner, PageHead } from './ui';

/* 邮件发放限额：按物品设定一封官方邮件最多发多少个。整份清单是一个文档，增删改都带读到的版本号整份提交；
   版本冲突或结果未确认时锁定写入，重新读取后才能继续。 */
type Access = { onExpired: () => void; onDenied: () => void };
/** The largest ceiling the server stores; what one grant really allows may be lower. */
const configuredMaximum = 1000000;

export function MailLimitsView({ onExpired, onDenied }: Access) {
  const noti = useNotiBar();
  const current = useGmRead<MailGrantSettings>('mail/grant-limits', onExpired, onDenied);
  const { busy, run } = useGmAction({ onExpired, onDenied });
  const [uncertain, setUncertain] = useState(false);
  const [editor, setEditor] = useState<{ itemId?: number }>();
  const data = current.data;
  const items = data?.items ?? [];
  const details = useItemDetails('mail', items.map(item => item.itemId), { onExpired, onDenied });
  const locked = busy || uncertain || current.busy || !data;
  function reload() { setUncertain(false); setEditor(undefined); current.refresh(); }
  /** The list is one document: an add, an edit and a removal each save the whole list with the revision this page read. */
  function save(limits: MailGrantLimit[]) {
    if (!data) return;
    void run(() => api<MailGrantSettings>('mail/grant-limits', { limits, expectedRevision: data.revision }, 'PUT'), () => {
      setEditor(undefined); setUncertain(false); current.refresh(); noti.success('发放上限已生效，下一次核对与发送就按它校验。');
    }, failure => {
      // A conflict means another page saved first, and an unconfirmed save may still have landed: both need a fresh read.
      const status = failure instanceof ApiError ? failure.status : undefined;
      if (status === undefined || status === 409 || status >= 500) { setUncertain(true); setEditor(undefined); current.refresh(); }
      return false;
    });
  }
  return <div className="page">
    <PageHead title="邮件发放限额" info="按物品设定一封官方邮件最多发多少个。没配置的物品沿用默认：1000 与物品堆叠上限取小。">
      {data && <span className="faint small">版本 {data.revision} · {data.updatedBy ?? '尚未配置'}{data.updatedAt && <> · <span className="mono">{bjTime(data.updatedAt)}</span></>}</span>}
      <Button size="small" icon={<ReloadOutlined />} loading={current.busy} disabled={busy} onClick={reload}>{uncertain ? '重新读取生效限额' : '刷新'}</Button>
      <Button size="small" type="primary" icon={<PlusOutlined />} disabled={locked} onClick={() => setEditor({})}>添加限额</Button>
    </PageHead>
    {uncertain && <LockBanner onReload={reload} busy={current.busy} what="限额" label="重新读取生效限额" />}
    <section className="panel" aria-label="单物品发放上限">
      <div className="toolbar"><strong style={{ fontSize: 13.5 }}>单物品上限</strong><span className="mono faint small">{items.length}</span>
        <span className="faint small" style={{ marginInlineStart: 'auto' }}>只约束一封邮件里这一件物品的数量；装备仍然每件占一个附件位</span></div>
      <Table<MailGrantLimitReport> className="ledger" size="small" rowKey="itemId" loading={current.busy} dataSource={items} pagination={false} scroll={{ x: 720 }}
        locale={{ emptyText: current.error ? '读取失败' : '还没有配置限额：所有物品都按 1000 与堆叠上限取小发放' }} columns={[
          { title: '物品', key: 'i', render: (_, row) => <span style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
            <ItemIcon itemId={row.itemId} brief={briefOf(details.details[row.itemId])} size="sm" />
            <ItemName itemId={row.itemId} brief={briefOf(details.details[row.itemId])} /></span> },
          { title: '配置上限', dataIndex: 'maximumCount', align: 'end', render: (value: number) => <span className="mono">{nf(value)}</span> },
          { title: '生效上限', dataIndex: 'effectiveMaximumCount', align: 'end', render: (value: number, row) => <span>
            <span className="mono">{nf(value)}</span>
            {value === 0 && <span className="faint small" style={{ marginInlineStart: 8 }}>这个物品不能通过邮件发放</span>}
            {value > 0 && value < row.maximumCount && <span className="faint small" style={{ marginInlineStart: 8 }}>受物品堆叠上限限制</span>}
            {row.equipment && <span className="faint small" style={{ marginInlineStart: 8 }}>每件占 1 格，每封最多 10 件</span>}</span> },
          { title: '', key: 'op', align: 'end', fixed: 'right', width: 150, render: (_, row) => <span style={{ display: 'inline-flex', gap: 2 }}>
            <Button size="small" type="text" disabled={locked} onClick={() => setEditor({ itemId: row.itemId })}>编辑</Button>
            <Popconfirm title={`删除物品 ${row.itemId} 的发放上限？`} description="删除后这个物品回到默认：1000 与堆叠上限取小。"
              okText="删除限额" cancelText="取消" disabled={locked} onConfirm={() => save(items.filter(item => item.itemId !== row.itemId).map(({ itemId, maximumCount }) => ({ itemId, maximumCount })))}>
              <Button size="small" type="text" danger disabled={locked}>删除</Button></Popconfirm></span> },
        ]} />
    </section>
    {editor && data && <LimitEditor key={editor.itemId ?? 'new'} items={items} details={details.details} itemId={editor.itemId} busy={busy}
      onExpired={onExpired} onDenied={onDenied} onClose={() => setEditor(undefined)} onSave={save} />}
  </div>;
}

function LimitEditor({ items, details, itemId, busy, onSave, onClose, onExpired, onDenied }: Access & { items: MailGrantLimitReport[];
  details: Record<number, ItemCatalogDetails | undefined>; itemId?: number; busy: boolean;
  onSave: (limits: MailGrantLimit[]) => void; onClose: () => void }) {
  const confirmLeave = useConfirmLeave();
  const existing = items.find(item => item.itemId === itemId);
  const [picked, setPicked] = useState<number | undefined>(itemId);
  const [maximum, setMaximum] = useState<number | null>(existing?.maximumCount ?? 1000);
  const [picker, setPicker] = useState(false); const [dirty, setDirty] = useState(false);
  const duplicate = !existing && !!picked && items.some(item => item.itemId === picked);
  const ok = !!picked && maximum !== null && Number.isInteger(maximum) && maximum >= 1 && maximum <= configuredMaximum && !duplicate;
  const close = () => { if (!busy) confirmLeave(dirty, onClose); };
  function submit() {
    const limit = { itemId: picked!, maximumCount: maximum! };
    // The document is replaced whole, so every other ceiling rides along unchanged.
    onSave([...items.filter(item => item.itemId !== limit.itemId).map(({ itemId: id, maximumCount }) => ({ itemId: id, maximumCount })), limit]);
  }
  return <Drawer open size={480} title={existing ? '编辑发放上限' : '添加发放上限'} onClose={close} mask={{ closable: false }} closable={!busy} keyboard={!busy}
    footer={<div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}><Button disabled={busy} onClick={close}>取消</Button>
      <Button type="primary" loading={busy} disabled={!ok} onClick={submit}>保存并生效</Button></div>}>
    <div className="form">
      <span className="faint small">一封官方邮件里这个物品最多发多少个。核对与发送都按它校验，超出时整封邮件被拒绝。</span>
      <div className="field"><span className="label">物品</span>
        <div style={{ display: 'flex', gap: 10, alignItems: 'center' }}>{picked
          ? <><ItemIcon itemId={picked} brief={briefOf(details[picked])} size="sm" /><ItemName itemId={picked} brief={briefOf(details[picked])} /></>
          : <span className="faint">尚未选择物品</span>}
          {!existing && <Button size="small" disabled={busy} onClick={() => setPicker(true)}>{picked ? '换一个' : '选择物品'}</Button>}</div>
        {duplicate && <span className="err">这个物品已经有上限了，去列表里编辑那一条</span>}</div>
      <div className="field"><label htmlFor="mail-limit-maximum">单次发放上限</label>
        <InputNumber<number> id="mail-limit-maximum" aria-label="单次发放上限" min={1} max={configuredMaximum} precision={0} style={{ width: 200 }} disabled={busy}
          value={maximum} onChange={value => { setMaximum(value); setDirty(true); }} {...numberFormat} />
        <span className="hint">1..{nf(configuredMaximum)}。实际生效值不会超过物品自己的堆叠上限，保存后列表里显示生效值。</span></div>
    </div>
    {picker && <ItemPicker purpose="limit" onExpired={onExpired} onDenied={onDenied} onClose={() => setPicker(false)} onConfirm={(adds) => {
      setPicked(adds[0].itemId); setDirty(true); return undefined;
    }} />}
  </Drawer>;
}
