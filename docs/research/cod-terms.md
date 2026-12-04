# COD《现代战争4》（MW4，2026）DMZ / 多人 术语调研

调研日期：2026-12-04。产出：`docs/research/cod-terms.json`（210 条，含 Category / KeepOriginal）。

## 1. 结论先行

- 游戏确实叫 **Call of Duty: Modern Warfare 4**（2026-10-23 发售，DMZ 抢先体验 10-20 开始），背景是朝鲜半岛。DMZ 主地图叫 **Hajin**（河津，朝韩俄交界的禁区），第 1 赛季（2026-11-06）加了地下设施 **X01**。
- 日志里的「EXO / Exo One / XO1 / X01」全是 **X01**，玩家口语读作 “Exo One”，**不是外骨骼**。游民星空的攻略也写「Exo-1（X01）」。
- 「I have an incredible cardinal」被译成「枢机主教」，结合上下文（前后都在说 301 卡、紫色可编码卡），判断是 **encodable card（可编码空白钥匙卡）** 的误听，不是武器。同类误听还有「incredible black card / incredible card」。
- 「Lieutenant Charles Stashroomkay / Stasher / lieutenant chow」= X01 钥匙 **Lt. Chol-Min's Stash Room**（Chol-Min 被听成 Charles）。
- 「Patriot XML」= 突击步枪 **Patriot XMR**；「Viper since / viper sense」= 特性 **Viper Sense**；「sanctioned kill list / assassination papers」= 情报物品 **Sanctioned Assassination List**；「juggy / juggie」= Juggernaut（重甲）。
- 简中客户端里枪名保留英文（游民星空攻略里写的都是 HAN 86、M4），所以枪名一律 `KeepOriginal: true`。

## 2. 参考来源

官方（callofduty.com，用浏览器读取正文）：
- DMZ Deep Dive Part 1（Hajin 地点、敌人、载具、HUD）：https://www.callofduty.com/blog/2026/10/call-of-duty-modern-warfare-4-dmz-deep-dive-hajin
- DMZ Deep Dive Part 2（FOB、特性、背包/护甲、3D 打印、悬赏）：https://www.callofduty.com/blog/2026/10/call-of-duty-modern-warfare-4-dmz-how-to-play-forward-operating-base-guide
- Season 1 公告（X01、Cronen Osprey、CSG-35、JAK 12）：https://www.callofduty.com/blog/2026/10/call-of-duty-modern-warfare-4-warzone-season-1-announcement （直接抓取超时，内容取自 dotesports / gamer.org / egamersworld 的转述）

百科：
- Wikipedia：https://en.wikipedia.org/wiki/Call_of_Duty:_Modern_Warfare_4
- Fandom DMZ/MW4（Boss、撤离、特性树）：https://callofduty.fandom.com/wiki/DMZ/Modern_Warfare_4

英文攻略站（社区整理，个别细节互相矛盾）：
- 武器表：https://games.gg/call-of-duty-modern-warfare-4/guides/all-gunsmith-weapons-and-how-to-unlock-them/ ，https://codmunity.gg/mw4-dmz
- 钥匙：https://metaradar.gg/modernwarfare4/dmz/keys ，https://dmzmap.com/keys ，https://gamerant.com/mw4-dmz-all-keys-locations/
- X01 / 深层金库：https://dmzmap.com/x01 ，https://codcentral.net/blog/mw4-dmz-x01-deep-vault-301-keycard/ ，https://detonated.com/xo1-deep-vault-guide-in-dmz-modern-warfare-4-season-1/
- Boss：https://dmzmap.com/bosses ，https://codcentral.net/blog/mw4-dmz-boss-board/
- 物品 / 护甲 / 背包：https://codmunity.gg/dmz/items ，https://dmzcodex.com/guides/dmz-armor-backpacks-guide/
- Argonaut：https://gamerant.com/mw4-dmz-argonaut-armor-locations-blueprint/ ，https://dmzmap.com/guides/argonaut-armor
- Viper Sense：https://codmunity.gg/dmz/traits/viper-sense
- 多人连杀 / 战场升级：https://gamelevate.com/mw4-multiplayer-killstreaks-field-upgrades-equipment/
- 载具：https://dmzcodex.com/guides/dmz-vehicles-guide/

简中攻略（用来推测官方简中译名）：
- 游民星空 DMZ 新手指南：https://www.gamersky.com/handbook/202610/2234331.shtml
- 游民星空 计数室金库：https://www.gamersky.com/handbook/202610/2233443.shtml
- 游侠网 钥匙房汇总：https://gl.ali213.net/html/2026-10/1819963.html
- 游侠网 DMZ 等级解锁：https://gl.ali213.net/html/2026-10/1817987.html

## 3. 哪些核实了，哪些是推断

Note 字段里的标注：
- `[官方 ...]`：callofduty.com 博客原文里有这个名字。
- `[攻略:...]`：只在社区攻略站查到（大多数武器、钥匙、Boss 细节都属于这一类，多个站点一致）。
- `游民星空/游侠网「…」`：中文名取自中文攻略站，看起来像是照着简中客户端写的（比如鬼村、清云村、天运赌场、临津农田、长山空军基地、嗅盐、金骷髅、无畏舰、典狱长、巨像、死亡追猎者），**但我没在游戏里核对过**。两个站点写法不一样的（牙獐/戈拉尼、章义/张义、艾斯克拉/伊斯克拉、特遣队员/干员、临津农田/农场），一个放 Zh，另一个放 ZhAliases。
- `中文自译`：找不到简中写法，我按玩家习惯自己翻的（比如深层金库、Argonaut 重甲、授权暗杀名单、原型射频模块、上尉 The Captain）。
- 「推断」：从日志上下文推出来的误听映射（encodable→incredible、two-plate→two player、Striga→Striker、mid pack 等）。

每一条都在官方或攻略站上查到过。日志中出现、但完全没查到资料的词**没有收录**（见第 6 节）。

## 4. 日志误译 → 对应词条

| 日志原文（ASR） | 原译 | 词条 |
|---|---|---|
| I have an incredible cardinal / incredible black card | 枢机主教 / 黑卡 | Encodable Blank Keycard（Misheard） |
| Patriot XML / XMR | 爱国者XML | Patriot XMR |
| sanctioned kill list / sanctioned assassination papers / no one needs sanctioned | 通缉名单 / 授权暗杀文件 / 被制裁 | Sanctioned Assassination List |
| viper sense / Viper since / viper's thing | 毒蛇感知 / 毒蛇 | Viper Sense |
| Exo One Tech Labs / exo-1 / XO1 / X01 / Xo one generators | 外骨骼一号 / 外骨骼机甲 | X01、Tech Lab、Power Generators |
| X R one biolab / exobiolab | 外生物实验室 | Bio Lab |
| DRC key / DCR locker / DC DLC locker / DCL vault locker | DRC本地钥匙 / DC储物柜 | DRC locker key |
| Deep Vault 301 / 106 / three out one | 301号金库 | Deep Vault 301/106/406 |
| Lieutenant Charles Stashroomkay / Stasher / lieutenant chow | 查尔斯·斯塔什鲁姆凯中尉 | Lt. Chol-Min's Stash Room |
| Emergency staff Excel | 急救人员、Excel | Staff Emergency Exfil Keycard |
| juggy / juggie / juggies | 水罐 / 补给车 / 甲哥 / 坦克 | juggernaut |
| argonaut / argy armor | 阿贡 / 阿尔戈英雄 / 阿戈号 | Argonaut Armor |
| colossus | 巨兽 / 科洛斯 | Colossus（巨像） |
| Rosie | 罗西 | Roze（罗兹） |
| Nitchin / niching / netshin key | 尼钦 / 尼奇 / 净身钥匙 | Netshin Tech Complex |
| Changsong airbase | 昌松机场 | Chang-san Air Base |
| wolf stadium | 狼体育场 | Wolves Stadium |
| dead town | 死城 | Deadtown（鬼村） |
| purple warlord | 紫色战神 / 战争领主 | Warlord（霰弹枪）+ Epic |
| Osprey | 鱼鹰 | Cronen Osprey |
| Z 55 Striker / the striker | 斯特里克 / 突击者 | WZ.55 Striga（推断） |
| kimbo | 金宝 / 金博 | akimbo（双持） |
| thermite | 燃烧瓶 / 燃烧弹 / 热成像炸 | thermite（铝热剂） |
| drill charges | 钻地弹 | Drill Charge |
| high tensile fibers | 高强度纤维 | High-Tenacity Fibers |
| executive card / executive | 高管卡 / 执行卡 / 执行者 | Executive Room key |
| sports test chamber | 体育测试室 | Small Test Chamber |
| proxy chat | 代理聊天 | proximity chat |
| apex attachment | 顶点配件 / 尖峰任务 | Apex attachment |
| the grid | 坐标点里 / 网格 | The Grid |
| the warden | 看守所 / 守卫 | The Warden（典狱长） |
| captain | 队长 / 船长 | The Captain |
| lieutenant(s) | 中尉 / 上尉 / 少校 / 少尉 混用 | Lieutenant（军官） |
| Aston Martin | 阿斯顿马丁 | Dreadnought（别名） |
| LT view（疑似 LTV） | 队长视角 | LTV |
| the vulcan / the squall / ISO Nightshade | 火山 / 暴风雪 / 夜影 | KG-7 Vulcan / Cronen Squall / ISO Nightshade |

## 5. Hotword（29 个）

Patriot XMR、Han 86、Kastov 762、Cronen Osprey、WZ.55 Striga、Warlord、Argonaut Armor、Large Secure Backpack、thermite、Drill Charge、Shock Stick、Encodable Blank Keycard、DRC locker key、Sanctioned Assassination List、Weapon Manual、Smelling Salts、X01、Deep Vault、Chang-san Air Base、Re-Education Center、Netshin Tech Complex、juggernaut、Colossus、Deathstalker、Blix、Roze、LTV、Dreadnought、Viper Sense。

选的都是日志里出现过、而且被 ASR 听错或被翻错的专有词。普通英文词（tank、orders、captain、compound 等）没有设成热词。

## 6. 存疑和待确认

1. **官方简中译名**：只拿到中文攻略站的写法，没在游戏里核对。最好请用户在简中客户端里核对 Boss、地点、X01 区域、Argonaut、Viper Sense、深层金库等的官方名，再改 Zh。
2. **Hajin 的中文名**：游民星空同一篇里既写「哈金禁区」又写「河津川高地」，暂时用「河津」。
3. **The Captain**：暂译「上尉」，避免和「队长」（队伍里的队长）混。官方简中待查。
4. **mid pack**：可能是 Medium Backpack，也可能是 med pack（医疗包），放在了 Medium Backpack 的 Misheard 里。
5. **tube vest / two player vest**：推断为 2-Plate Armor Vest 的误听，证据比较弱。
6. **Blix 被听成 Bix**：「Oligocene Bix」等句子上下文不完整。
7. **日志里出现、但没查到资料的词（没有收录）**：Pulse（看着像队友 ID）、Goldie/Golly/Gold（用户本人的昵称，**不要**设成术语）、Spain（"go to Spain for the chemist"，可能是某地名的误听）、comms module（可能是某个打印材料）、aluminum reconstruction、statues（"admin offices need a statue"，可能是某件贵重物品）、ROI video feed（X01 任务步骤）。
8. **现有 `glossary.default.json` 里可能是 MW2 DMZ 时代的旧词**：MW4 DMZ 里没查到「buy station（买站）」「assault armor（突击装甲）」；「gas（毒圈）」在 MW4 是辐射风暴（radiation），我加了「辐射区」词条。合并时建议：
   - 给现有「自救针 self-revive」加 EnAlias `Self-Revive Kit`、`self-revives`；
   - 现有「真人 player」和新增的「干员 operator」并存，看是否要统一；
   - 现有「空白卡 blank card」和新增的「可编码空白钥匙卡」意思重叠，二选一或者合并；
   - 现有「大背包 large backpack」保留，新增的是 Large Secure / Scavenger 等具体型号。
9. 多人模式只收录了常被提到的连杀和战场升级（UAV 已在现有词表里）。12 张核心多人地图名没查到可靠清单，没有收录。
