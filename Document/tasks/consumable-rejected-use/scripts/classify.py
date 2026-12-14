import json, collections, sys, re
S = sys.argv[1]
items = {}
for l in open(f'{S}/dump/items.jsonl'):
    d = json.loads(l); items[d['Id']] = d
srv = {}
for l in open(f'{S}/server.jsonl'):
    d = json.loads(l); srv[d['Id']] = d

def sec(it, n):
    for s in it['S']:
        if s['Name'] == n: return s['V']
    return None
def name(i):
    n = sec(items[i], '[name]'); return n[0] if n else '?'
def unnamed(i):
    n = name(i); return n == '?' or re.fullmatch(r'name_\d+', n) is not None

KNOWN = set("""[name] [name2] [explain] [flavor text] [grade] [attach type] [rarity] [weight] [usable job] [minimum level] [stack limit] [icon] [field image] [icon mark] [stackable type] [item group name] [item category] [price] [value] [creation rate] [move wav] [use wav] [cool time] [cooltime group] [cooltime maintenance] [effect maintenance] [stat change duration] [action usable place] [action usable dungeon] [impossible contents] [sub type] [expert type] [need material] [usable period] [daily purchase limit] [npc gift disallowance] [finish point price]""".replace('] [', ']|[').split('|'))
EFFECT = set("""[hp recovery]|[mp recovery]|[active status recovery]|[except status recovery]|[stat change]|[my status]|[buff]|[appendage group]|[element attack posion]|[summon apc]|[change ultimate skill cutscene]""".split('|'))
KNOWN |= EFFECT | {'[exp bonus rate]', '[usable expired item]'}
# Restriction tags the ordinary-use rule understands; an item carrying only these and no effect has no server effect.
KNOWN |= {'[maximum level]', '[total usable count]', '[usable dungeon]', '[limit dungeon]', '[daily delete item]', '[use effect explain]', '[APID string]'}
ORDINARY_TYPES = {'[waste]', '[unlimited waste]', '[waste instant item]', '[town and dungeon]',
                  '[unlimited town and dungeon]', '[expert town potion]', '[throw]', '[disguise]',
                  '[item upgrad buff usual upgrade]'}
PACKAGE_TYPES = {'[cera package]', '[booster]', '[cera booster]', '[booster random]', '[booster selection]',
                 '[usable cera package]', '[upgradable legacy]', '[random upgradable legacy]'}
DEDICATED_TYPES = {'[enchant waste]': '0x0110 附魔卡', '[avatar emblem]': '0x00C9/0x0379 徽章',
                   '[dye]': '0x01F3 染色', '[gold kaleido]': '0x0051 品级调整箱',
                   '[couple room item]': '0x03FD 婚房道具', '[flag gem]': '公会合成材料'}
NON_USE_TYPES = {'[material]', '[material expert job]', '[quest]', '[coupon]', '[stackable legacy]'}
NO_IMPL_TYPES = {'[upgrade limit cube]', '[auto use special buff]', '[quest receive]', '[creature expitem]',
                 '[multi upgradable legacy]', '[multi upgradable legacy bonus cera]', '[legacy]', '[apc legacy]',
                 '[set]', '[avatar gift]', '[scale effect]', '[global effect]', '[quiz item]', '[unlimited etc]',
                 '[contract]', '[auto enchant]', '[item upgrad buff amplify upgrade]', '[roulette buff]',
                 '[equipment effect]', '[random ss upgradable legacy]', '[random goblin upgradable legacy]',
                 '[material instant item]', '[random disguise]', '[creature]', '[stackable]'}

# 0x0204 / dedicated action acceptance (server code at HEAD 64860bb2c)
def action_ok(i, a, s):
    r = s['ActionReadable']
    if i in (10000104, 10000105, 10000106, 10000107, 10000108): return '0x0204#55 宾果盒'
    if a == '[add fatigue]': return '0x0204#58 疲劳药' if r else None
    if i in (10006007, 10157196, 490003166, 490003186): return '0x0204#77 任务完成券'
    if a == '[change growth equipment]': return '0x0204#88 成长武器期限' if r else None
    if s['LostLand']: return '0x0204#99/101 遗忘之地'
    if a == '[rent point]': return '0x0204#105 幸运星' if r else None
    if i == 2683466: return '0x0204#107 随机疲劳药'
    if i == 10157209: return '0x0204#123 光环栏'
    if a == '[any quest clear]': return '0x0204#126 指定任务券' if r else None
    if i in (490003589, 490001020, 490001021): return '0x0204#131 魔豆/合成'
    if a == '[story book]': return '0x0204#135 故事书' if r else None
    if i == 10155510: return '0x0204#144 公会副本延期'
    if i == 490002057: return '0x0204#149 幸运气球'
    if a == '[guess number item]':
        return '0x0204#150 猜数字' if r else None
    if a == '[add dimension dungeon enter count]': return '0x0204#151 异界追加' if r else None
    if i in (490002340, 490002341, 490002342, 490002425): return '0x0204#154/155 潜水'
    if i in (10157319, 490002303, 490003513): return '0x0204 史诗之路账号次数券'
    if i == 490002847: return '0x002C/0x0204 赫拉斯次数券'
    if a == '[level up ticket]': return '升级券' if r else None
    if a == '[character name change]': return '0x002C 改名卡' if i == 2682290 else None
    if a == '[class change]': return '0x01F7 转职书' if r else None
    if a == '[repair coupon]': return '0x0017 修理券' if r else None
    if a == '[repair equipment]': return '0x0017 修复剂' if i == 10015551 else None
    if a == '[love point coupon]': return '0x03F5 爱情点数券'
    if a == '[teleport to partner]': return '0x03FB 配偶传送' if r else None
    if a == '[guild hongbao]': return '0x04EF 公会红包' if i in (490003263, 490003264, 490003265, 490003266) else None
    if s.get('Reinforce'): return '强化/增幅专用（' + s['Reinforce'] + '）'
    if s.get('Outworld'): return '0x00CC 异界装备材料'
    if s.get('AvatarPlus'): return '0x0447 装扮合成器'
    if s['CargoStone']: return '0x022E 跨界石'
    if s['Forging']: return '锻造/强化消耗品'
    if s['Drill']: return '开孔'
    if s['AvatarCompound']: return '装扮合成'
    if s['Expansion']: return '背包/仓库扩容'
    if a == '[compound item]' and s['Recipe']: return '合成'
    if a == '[rent point]' and i == 10002998: return '幸运星'
    return None

rows = []
for i, it in items.items():
    s = srv[i]
    t = (sec(it, '[stackable type]') or ['(none)'])[0]
    a = s['Action']
    inc = sec(it, '[increase status type]')
    cat = reason = route = None
    if i == 24: cat, route = 'ok', '0x002C 宠物饲料'
    elif i == 25: cat, route = 'ok', '0x0064 宠物改名'
    elif i == 42 or i == 1: cat, route = ('ok', '0x001E 复活币') if i == 42 else ('nonuse', None)
    elif i in (490002057,) or i in range(10000104, 10000109):
        cat, route = 'ok', '0x002C/0x0204 活动盒'
    elif i in (898, 10151255, 36, 37): cat, route = 'ok', '聊天喇叭'
    elif i in (2600479, 2600480, 2600481, 2682573, 2682574, 2682575): cat, route = 'ok', '怪物卡片合成'
    elif i in (2600471, 2600472, 2600473): cat, route = 'ok', '个人商店人偶'
    elif i == 10002928: cat, route = 'ok', '钓鱼音乐盒'
    elif not a and (s.get('Reinforce') or s.get('Outworld') or s.get('AvatarPlus')):
        cat, route = 'ok', action_ok(i, '(none)', s)
    elif inc is not None:
        if s['Exp']: cat, route = 'ok', '0x001E/0x002C 经验道具'
        else:
            kind = inc[0] if inc else '?'
            cat, reason = 'reject', f'经验道具不受支持({kind})' if kind not in ('[expUp]', '[expPercentUp]') else '经验道具声明不可读（类型非[etc] 0 等）'
    elif s['Drawing']: cat, route = 'ok', '0x002C 副职业图纸学习'
    elif a:
        route = action_ok(i, a, s)
        if route: cat = 'ok'
        else: cat, reason = 'reject', f'动作未实现 {a}'
    elif t in PACKAGE_TYPES:
        if s['PackageExpands'] and t in ('[cera package]', '[cera booster]'):
            cat, route = 'expand', '获得即展开'
        elif s['Package'] == 'Lottery':
            cat = 'ok' if s.get('LotteryRoll') == 'ok' else 'reject'
            route, reason = '0x001B 罐子', (None if cat == 'ok' else f"罐子定义不支持 {s['PackageIssue'] or '奖池形状'}")
        elif s['Package'] not in (None, 'Unsupported') and not s['PackageIssue']:
            cat, route = 'ok', f"开启 {s['Package']}"
        else:
            iss = s['PackageIssue'] or ''
            iss = re.sub(r':\d+$', '', iss)
            cat, reason = 'reject', f'礼包内容不支持 {iss[:60]}'
    elif t == '[teleport potion]' or t == '[npc teleport potion]':
        cat, route, reason = ('ok', '0x00ED 传送药', None) if s['Teleport'] else ('reject', None, '传送药定义不支持')
    elif s['SharedEffect'] is not None and t in ('[only effect]', '[random reward item]'):
        cat, route, reason = ('ok', '0x00FB 共享特效', None) if s['RuleReadable'] and s['RuleConsumed'] else ('reject', None, '共享特效不可读/不消耗')
    elif t in ORDINARY_TYPES:
        if s['Ordinary']: cat, route = 'ok', '0x002C 普通使用'
        else:
            cat = 'reject'
            if not s['RuleReadable']:
                if s['JobTokens']: reason = '职业声明不识别 ' + ','.join(s['JobTokens'][:2])
                elif s['PlaceTokens']: reason = '地点声明不识别 ' + ','.join(s['PlaceTokens'][:2])
                else: reason = '标量声明不可读'
            else:
                roots = [x['Name'] for x in it['S']]
                extra = [r for r in roots if r not in KNOWN]
                eff = [r for r in roots if r in EFFECT]
                if t == '[disguise]': reason = '变装形状/模型不支持'
                elif t == '[throw]': reason = '投掷物形状不支持（无[int data]或额外标签）'
                elif t == '[item upgrad buff usual upgrade]': reason = '强化药形状不支持'
                elif extra: reason = '含未审标签 ' + ','.join(sorted(extra)[:3])
                elif not eff: reason = '无效果声明'
                else: reason = '其他'
    elif t in DEDICATED_TYPES:
        cat, route = ('nonuse', DEDICATED_TYPES[t]) if t == '[flag gem]' else ('dedicated', DEDICATED_TYPES[t])
    elif t == '[recipe]':
        cat, route = 'recipe', ('可制作' if s['Recipe'] else '制作不支持')
    elif t in NON_USE_TYPES or t == '(none)':
        cat = 'nonuse'
    elif t == '[etc]':
        cat = 'nonuse_etc'
    elif t in NO_IMPL_TYPES:
        cat, reason = 'reject', f'类型无实现 {t}'
    elif t == '[feed]':
        cat, route = 'ok', '饲料'
    else:
        cat, reason = 'reject', f'未分类类型 {t}'
    rows.append(dict(id=i, type=t, action=a, cat=cat, route=route, reason=reason, name=name(i), unnamed=unnamed(i), path=it['Path']))

json.dump(rows, open(f'{S}/classified.json', 'w'), ensure_ascii=False)
