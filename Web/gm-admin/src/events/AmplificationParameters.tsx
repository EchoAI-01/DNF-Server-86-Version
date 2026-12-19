import { InputNumber } from 'antd';
import type { ParameterEditorProps } from './eventModels';

const fields = [
  { key: 'successBonusPoints', label: '成功率加成（百分点）' },
  { key: 'failureProtectionPercent', label: '失败保护概率（%）' },
] as const;
type Parameters = Record<typeof fields[number]['key'], number | null>;

export function initialAmplification(value: unknown): Parameters {
  const saved = value as Partial<Parameters> | null;
  return {
    successBonusPoints: saved?.successBonusPoints ?? null,
    failureProtectionPercent: saved?.failureProtectionPercent ?? null,
  };
}

export function prepareAmplification(value: unknown) {
  const parameters = initialAmplification(value);
  for (const { key, label } of fields) {
    const n = parameters[key];
    if (n === null || !Number.isInteger(n) || n < 0 || n > 100)
      return { error: `${label}须为 0 至 100 的整数。` };
  }
  return { value: parameters };
}

export function AmplificationParameters({ value, onChange, disabled }: ParameterEditorProps) {
  const parameters = initialAmplification(value);
  return <>
    <span className="faint small">仅普通 NPC 增幅。成功率与同类秘药最高加成相加，最高 100%。失败时先判定活动保护，命中后保级、不碎、不扣券，照常扣金币和材料。</span>
    <div style={{ display: 'flex', flexWrap: 'wrap', gap: 12 }}>
      {fields.map(({ key, label }) => <label key={key} className="small">
        {label}
        <InputNumber aria-label={label} size="small" min={0} max={100} disabled={disabled}
          value={parameters[key]} onChange={n => onChange({ ...parameters, [key]: n })} />
      </label>)}
    </div>
  </>;
}
