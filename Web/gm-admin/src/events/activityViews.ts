import type { ComponentType } from 'react';
import { WeeklyAttendanceSettings, type ActivitySettingsProps } from './WeeklyAttendanceSettings';
import { JoustSettings } from './JoustSettings';
import { BingoParameters, initialBingoRules } from './BingoParameters';
import { AmplificationParameters, initialAmplification, prepareAmplification } from './AmplificationParameters';
import { DropRateParameters, initialDropRates } from './DropRateParameters';
import { DiceBoardParameters } from './DiceBoardParameters';
import { GrowthEquipmentParameters, initialGrowthEquipment } from './GrowthEquipmentParameters';
import { LuckyCharacterParameters, initialLuckyCharacter, prepareLuckyCharacter } from './LuckyCharacterParameters';
import { LuckyBalloonParameters, initialLuckyBalloon } from './LuckyBalloonParameters';
import { GrowthSupportParameters, initialGrowthSupport, prepareGrowthSupport } from './GrowthSupportParameters';
import { initialPhoenixWeapon, PhoenixWeaponParameters } from './PhoenixWeaponParameters';
import { SnorkelingParameters, initialSnorkelingPhase } from './SnorkelingParameters';
import { MahjongParameters, initialMahjong } from './MahjongParameters';
import { HotTimeParameters, hotTimeParameters } from './HotTimeParameters';
import type { EventEntry, ParameterEditorProps } from './eventModels';
import { GuessNumberParameters, initialGuessNumber } from './GuessNumberParameters';
import { SeriaCommissionParameters, initialSeriaCommission, prepareSeriaCommission } from './SeriaCommissionParameters';

type ActivityView = {
  label: string;
  parameters?: {
    Editor: ComponentType<ParameterEditorProps>;
    initialValue: (parameters: unknown) => unknown;
    prepare?: (value: unknown) => { value: unknown } | { error: string };
  };
  Settings?: ComponentType<ActivitySettingsProps>;
  statusDetails?: (entry: EventEntry) => string[];
  toggleNotice?: { enable: string; disable: string };
  configureNotice?: string;
};

function appliedNotice(entry: EventEntry) {
  return entry.appliedRevision === entry.revision && entry.appliedActive === (entry.status === 'active')
    ? '通知状态已协调' : '通知状态待协调';
}

export const activityViews: Readonly<Record<string, ActivityView>> = {
  'recommended-clear': { label: '适正地下城通关活动' },
  'pair-puzzle': { label: '翻牌配对' },
  'dice-board': {
    label: '骰子棋盘',
    parameters: { Editor: DiceBoardParameters, initialValue: parameters => parameters },
  },
  'phoenix-weapon': {
    label: '凤凰武器活动',
    parameters: { Editor: PhoenixWeaponParameters, initialValue: initialPhoenixWeapon },
  },
  'growth-equipment': {
    label: '灵跃武器活动',
    parameters: { Editor: GrowthEquipmentParameters, initialValue: initialGrowthEquipment },
  },
  'guess-number': { label: '猜数小游戏', parameters: { Editor: GuessNumberParameters, initialValue: initialGuessNumber } },
  'slot-machine': { label: '好运袖珍罐' },
  'lucky-pick': { label: '幸运抽签' },
  'pcroom-time-point': { label: '网吧在线点数' },
  'sheep-farm': { label: '小羊牧场' },
  bingo: {
    label: '数字揭秘赢好礼',
    parameters: { Editor: BingoParameters, initialValue: initialBingoRules },
  },
  'seria-commission': {
    label: '赛丽亚特殊委托',
    parameters: { Editor: SeriaCommissionParameters, initialValue: initialSeriaCommission, prepare: prepareSeriaCommission },
    configureNotice: '每账号每天首次达标进城抽一次，每期最多中签一次。新概率适用于尚未抽签的账号。',
  },
  'weekly-attendance': { label: '累计周签到', Settings: WeeklyAttendanceSettings },
  'lucky-balloon': {
    label: '幸运气球',
    parameters: { Editor: LuckyBalloonParameters, initialValue: initialLuckyBalloon },
    configureNotice: '修改设置从后续有效通关、投镖及重置生效。已有飞镖、盘面和邮件保留。',
  },
  'growth-support': {
    label: '全职业成长支援',
    parameters: { Editor: GrowthSupportParameters, initialValue: initialGrowthSupport, prepare: prepareGrowthSupport },
    configureNotice: '首次启用后固定本期时间与档位。调整规则时请创建新期次。',
    toggleNotice: {
      enable: '在配置有效期内，奖励绑定账号首个完成达档结算的新角色。',
      disable: '暂停等级奖励，已经发出的邮件仍可领取。',
    },
  },
  snorkeling: {
    label: '夏日海底大冒险',
    parameters: { Editor: SnorkelingParameters, initialValue: initialSnorkelingPhase },
    configureNotice: '选择与当前客户端及服务端 PVF 一致的期次。换期保留账号累计次数和浮潜设备等级。',
  },
  mahjong: { label: '麻将挑战', parameters: { Editor: MahjongParameters, initialValue: initialMahjong } },
  'fatigue-reward': { label: '消耗疲劳累计领奖' },
  joust: {
    label: '骑士马战大竞猜',
    Settings: JoustSettings,
    toggleNotice: {
      enable: '活动仅在配置的有效期内允许下注；已有投注和奖励记录保留，不会重复发奖。',
      disable: '停用后禁止新下注；已有投注的轮次仍会继续结算并发放奖励。',
    },
    configureNotice: '保存配置保留已有轮次和投注；有效期控制新参与，已有投注仍会结算。活动启停请使用列表中的独立操作。',
  },
  'unlimited-fatigue': {
    label: '无限疲劳',
    statusDetails: entry => [entry.status === 'active' ? '已暂停扣除疲劳' : '正常扣除疲劳', appliedNotice(entry)],
    toggleNotice: {
      enable: '有效期内暂停扣除疲劳，零疲劳角色也可进入地下城；不会补满余额。',
      disable: '停用后，后续进图、换房及竞技地下城每轮恢复扣除疲劳，现有余额保留。',
    },
  },
  'npc-amplification': {
    label: '增幅活动',
    parameters: { Editor: AmplificationParameters, initialValue: initialAmplification, prepare: prepareAmplification },
    toggleNotice: {
      enable: '有效期内普通 NPC 增幅享受成功率加成和失败保护。图标按分钟刷新，结算以实际时间为准。',
      disable: '停用后立即恢复原增幅规则，已使用的秘药继续生效。',
    },
  },
  'drop-rate': {
    label: '爆率提升',
    parameters: { Editor: DropRateParameters, initialValue: initialDropRates },
    statusDetails: entry => [entry.status === 'active' ? '使用配置倍率' : '倍率为 1', appliedNotice(entry)],
    toggleNotice: {
      enable: '有效期内按配置的倍率增加地面掉落的抽取次数，结束后恢复 1 倍。',
      disable: '停用后，配置的入口恢复 1 倍；已生成的房间和掉落不变。',
    },
  },
  'lucky-character': {
    label: '幸运角色',
    parameters: { Editor: LuckyCharacterParameters, initialValue: initialLuckyCharacter, prepare: prepareLuckyCharacter },
    toggleNotice: {
      enable: '有效期内为所选职业开启幸运角色福利。',
      disable: '停用后，新进副本和之后提交的任务取消幸运收益；进行中的副本按入场资格结算。',
    },
  },
  'hot-time': {
    label: '疲劳燃烧',
    parameters: { Editor: HotTimeParameters, initialValue: value => value, prepare: hotTimeParameters },
    configureNotice: '本期首次启用后锁定参数及有效期。需要调整时，请新建期次。',
  },
  'new-year-gift-box': {
    label: '2017新年礼盒',
    toggleNotice: {
      enable: '有效期内在商城开放2017新年感恩、庆贺、吉运礼盒（每账号各限购一次，仅限点券且不可赠送）。重开活动不会重置已购历史。',
      disable: '停用后隐藏并禁止购买三款新年礼盒；已购买记录和已发放物品、契约保持不变。',
    },
    configureNotice: '账号购买组历史永久保存；调整有效期或停用后重新启用不会重置已购账号的限购次数。',
  },
};

export function activityView(type: string): ActivityView | undefined {
  return Object.hasOwn(activityViews, type) ? activityViews[type] : undefined;
}
