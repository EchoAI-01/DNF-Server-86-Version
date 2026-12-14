import json,collections,sys,csv
S=sys.argv[1]
rows=json.load(open(f'{S}/classified.json'))
A,B,C,D='A 现有信息可直接做','B 服务端可先做，需实机确认一次','C 需要客户端协助','D 建议不做/死数据'
act={
 '[any quest clear]':(A,'动作126已有静态+实帧，只需按券扩白名单与奖励口径'),
 '[quest clear]':(A,'动作77已实帧，按PVF等级/奖励扩展'),
 '[change growth equipment]':(C,'成长武器券末位操作数含义未知（2683260）'),
 '[level up ticket]':(A,'升级券已实现，仅[impossible contents] gift 等声明未放行'),
 '[upgrade cargo]':(B,'扩容领域已有；A21动作45静态指向金库升级，需一次实帧'),
 '[upgrade inventory]':(B,'扩容领域已有，缺该券的实帧'),
 '[upgrade account cargo]':(B,'扩容领域已有，缺该券的实帧'),
 '[avatar inventory expansion]':(B,'扩容领域已有，缺该券的实帧'),
 '[portable upgrade]':(B,'随身强化已有10007838/9路径，其余模板需确认消耗与等级上限'),
 '[portable amplify]':(B,'随身增幅器，部分带[need material]'),
 '[new portable upgrade]':(B,'随身强化器'),'[new portable amplify]':(B,'随身增幅器'),
 '[init dimension dungeon count]':(B,'异界额度领域已有，参数=副本列表；缺实帧确认动作与回包'),
 '[class change]':(B,'0x01F7已实现两本；转换书/回归之书语义不同，需确认选择界面字段'),
 '[equipment purify]':(B,'异界净化表已覆盖多数，表外项需补证'),
 '[free repair equipment]':(B,'0x0017修理已有，免费范围需确认'),
 '[equipment item period change]':(C,'候选动作132，目标槽与16种映射需实帧'),
 '[extend item period]':(C,'目标选择与叠加边界需实帧'),
 '[change phoenix period]':(C,'参数含义未知'),
 '[first awaken clear]':(C,'需一觉链、转职与技能投影的实机回包'),
 '[second awaken clear]':(C,'需一觉链、转职与技能投影的实机回包'),
 '[achievement quest clear]':(C,'需与称号簿/成就的客户端投影'),
 '[up layer despair dungeon]':(C,'绝望之塔券的UI与请求未知'),
 '[clear layer despair dungeon]':(C,'绝望之塔券的UI与请求未知'),'[elevator tower of despair]':(C,'绝望之塔券的UI与请求未知'),
 '[compound item]':(C,'21组参数的实际协议未知'),
 '[change creature]':(C,'候选动作64，宠物目标与保留字段需实帧'),
 '[change creature random]':(C,'随机格式未知'),'[creature growth]':(C,'候选动作106'),'[creature use item]':(C,'参数含义需实帧'),
 '[rent point]':(B,'幸运星动作105已实帧，其余4种增量模板需确认'),
 '[add dimension dungeon enter count]':(B,'同族10158126已实现，另3张原生入口待核'),
 '[add enter limit dungeonincount]':(B,'赫拉斯次数券已实现，同族模板副本不同'),
 '[character name change]':(B,'改名卡已实现商城卡，其余模板需确认入口'),
 '[kaleido]':(B,'0x0051品级调整已实现，动作版入口需确认'),
 '[ridable item]':(C,'外观对象与旁观同步全在客户端'),
 '[reset all skill cooltime]':(C,'技能冷却路径'),'[reset second grow skill cooltime]':(C,'动作81已静态定位，缺成功回包与技能状态'),
}
def tier(r):
    rs=r['reason']; a=r['action']
    if r['unnamed']: return D,'无本地化名称，大概率未投放'
    if rs.startswith('动作未实现'):
        if a in act: return act[a]
        return C,'动作号/请求/语义未取证（多为活动玩法，见#371矩阵B3/R）'
    if '罐子定义不支持' in rs:
        if 'Invalid lottery reward' in rs: return A,'金币罐：奖励ID 0=金币，服务端只特判了7615'
        if 'material' in rs: return B,'需钥匙的罐子，[lottery use need item]扣料，需确认0x001B是否带材料槽'
        return B,'奖池形状'
    if rs.startswith('经验道具不受支持'): return C,'[expUpByPercent]折算公式未知，参照服也拒绝'
    if rs.startswith('经验道具声明不可读'): return A,'只是[stackable type]非[etc] 0 的读取限制'
    if rs.startswith('类型无实现'):
        t=r['type']
        if t=='[legacy]': return D,'旧版韩文残留(乱码名)'
        return C,'整类没有协议与语义证据'
    tags=rs.replace('含未审标签 ','')
    easy={'[maximum level]','[limit dungeon]','[usable dungeon]','[use effect explain]','[create date]','[daily delete item]','[total usable count]','[APID string]'}
    if rs.startswith('含未审标签') and any(t in tags for t in ('[usable event]','[unseal scroll level limit]')) and all(t in easy|{'[usable event]','[unseal scroll level limit]'} for t in tags.split(',')):
        return B,'活动开关/解封等级限制，需确认对应活动与客户端提示'
    if rs.startswith('含未审标签') and all(t in easy for t in tags.split(',')):
        return A,'0x002C已通，只差服务端理解该限制标签'
    if rs.startswith('含未审标签'):
        if 'monster summons' in tags or 'summon npc' in tags: return C,'召唤怪物/NPC，需副本同步与掉落口径'
        return C,'额外效果标签语义需客户端确认'
    if rs=='无效果声明': return C,'效果按物品ID写在客户端，需逐项确认'
    if rs.startswith('变装') or rs.startswith('投掷'): return B,'0x002C已通，形状/模型逐项核对'
    if rs.startswith('标量'): return C,'重复声明的值互相冲突，需A21静态确认取哪一个'
    if rs.startswith('职业声明') or rs.startswith('地点声明'): return C,'职业/地点名称不在A21表中（如[pall]），疑为笔误'
    return C,'其他'
out=collections.defaultdict(lambda: collections.Counter())
rj=[r for r in rows if r['cat']=='reject']
res=[]
for r in rj:
    t,why=tier(r); res.append((t,why,r)); out[t][why]+=1
for t in sorted(out):
    print('==',t,sum(out[t].values()))
    for k,v in out[t].most_common(): print('  ',v,k)
with open(f'{S}/拒绝项可做性分级.csv','w',newline='',encoding='utf-8-sig') as f:
    w=csv.writer(f); w.writerow(['分级','依据','物品ID','名称','stackable type','action type','拒绝原因','PVF路径'])
    for t,why,r in sorted(res,key=lambda x:(x[0],x[1],x[2]['id'])): w.writerow([t,why,r['id'],r['name'],r['type'],r['action'] or '',r['reason'],r['path']])
