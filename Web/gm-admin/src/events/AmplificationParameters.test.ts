import { expect, it } from 'vitest';
import { initialAmplification, prepareAmplification } from './AmplificationParameters';

it('增幅参数保留零值和上限，未配置时两项必填', () => {
  const saved = { successBonusPoints: 0, failureProtectionPercent: 100 };
  expect(prepareAmplification(initialAmplification(saved))).toEqual({ value: saved });
  expect(prepareAmplification(initialAmplification(null))).toHaveProperty('error');
  for (const invalid of [null, -1, 0.1, 101, '5']) {
    for (const key of Object.keys(saved))
      expect(prepareAmplification({ ...saved, [key]: invalid })).toHaveProperty('error');
  }
});
