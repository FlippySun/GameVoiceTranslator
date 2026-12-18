# 《三角洲行动》（Delta Force）烽火地带 / 全面战场 术语调研

调研日期：2026-12-18。产出：`src/GVT.Core/Terms/Packs/delta-force.json`（177 条词，38 条快查报点，`Extends: "fps"`）；回归语料 `corpus/packs/delta-force.en2zh.tsv`、`corpus/packs/delta-force.zh2en.tsv`（各 15 句）。

## 1. 结论先行

- 当前赛季：国服 S12「微光」（2026-11-05），海外叫 **Season Aurora**（2026-11-10）。新干员 **野火 = Martelo**；巴克什焕新为 2.0，加阵营对抗；全面战场新图 **天际港 = Zenith Port**（有海啸大事件「巨浪」）；新枪 AN94。
- 烽火地带（**Operations**，萌娘百科英文页写 Hazard Operations）现有 6 张图：**零号大坝 Zero Dam、长弓溪谷 Layali Grove、航天基地 Space City、巴克什 Brakkesh、潮汐监狱 Tide Prison、AZ3（核电站，S10 加入）**。
- 全面战场（**Havoc Warfare**，玩家多简称 Warfare）在用地图 14 张，Akh Canal 在 S12 下架（见第 3 节对照表）。
- 干员 18 名，中英名对照已理清（见第 3 节）。容易弄错的几个：**红狼 = D-Wolf（Kai Silva），威龙 = Vyron（王宇昊）**，不是按字面「Red Wolf」；**骇爪 = Hackclaw**，本名麦晓雯（玩家也叫「麦小鼠」）；**蛊 = Toxik**，本名 Zoya（BWIKI 里单列了个「佐娅」，是同一个人）；**回响 = Morse**（游民星空 S9 公告写「回声」）。
- 货币 **哈夫币 = Tekniq Alloy**（不能直译「技术合金」）；**曼德尔砖 = MandelBrick**；死亡不掉的格子 **安全箱 = Safe Box**（与地图上的保险箱 safe 区分）；**特勤处 = Black Site**。
- 8 个 Boss：赛伊德 Saeed（大坝）、雷斯 Reis（长弓，外号地狱黑鲨 / Abyss Shark）、德穆兰 Desmoulins 与哈德森 Hudson（航天，二选一）、格赫罗斯 Ghroth（典狱长 Warden）与渡鸦 Raven（潮汐监狱）、H1000（AZ3）、蓝鹰直升机 Blue Eagle（巴克什）。
- 简中客户端枪名保留英文型号（M4A1、K416、ASh-12……），所以枪名一律 `KeepOriginal: true`。

## 2. 参考来源（均于 2026-12-18 访问）

官方 / 半官方：
- 国服官网：https://df.qq.com/main.shtml
- 国服 S12 微光前瞻：https://df.qq.com/cp/a20261023homesite/tab1.html
- 国服地图工具（全面战场地图中文名）：https://df.qq.com/cp/a20240729directory/
- Steam 简中更新公告「微光」（直接抓取超时，内容取自搜索摘要）：https://store.steampowered.com/news/app/2507950/view/676261964507253470?l=schinese
- Garena 官方 Operations Mode 101（Stash、Safebox、Black Site、Tekniq Alloy、撤离类型、稀有度）：https://deltaforce.garena.com/en/news/system/RMDWVM
- 哔哩哔哩 BWIKI 载具 / 干员页：https://wiki.biligame.com/deltaoperation2024/%E8%BD%BD%E5%85%B7 ，https://wiki.biligame.com/deltaoperation2024/%E5%B9%B2%E5%91%98

英文资料站：
- senseos 干员表（代号、本名、兵种、赛季、技能）：https://senseos.gg/guides/delta-force/operators-list/
- senseos 地图表：https://senseos.gg/guides/delta-force/maps/
- senseos Boss / 货币 / 安全箱：https://senseos.gg/guides/delta-force/bosses/ ，https://senseos.gg/guides/delta-force/currencies/ ，https://senseos.gg/guides/delta-force/safe-box/
- th.gl 数据库（Boss 全称、武器表）：https://deltaforce.th.gl/db/bosses ，https://deltaforce.th.gl/db/weapons
- Liquipedia 地图：https://liquipedia.net/deltaforce/Portal:Maps
- timesaver 大红物品：https://timesaver.gg/blog/delta-force-red-items
- 大坝区域（Admin Area / Barracks / Cement Plant / Major Substation / Visitor Center）：https://game-delta.asia/articles/dam-zero-map/ ，https://www.indiatodaygaming.com/news/story/delta-forces-zero-dam-explained-routes-loot-and-extraction-tactics-6448
- 长弓溪谷地名（Sparkling Empress Hotel 等）：https://gamegrids.io/delta-force/maps/layali-grove/
- 航天基地地名（Central Command、Centrifuge、CEO Office）：https://topuplist.com/blogs/detail/delta-force-fortune-run-treasure-map-locations
- 难度英文名：https://zh.moegirl.org.cn/en/%E4%B8%89%E8%A7%92%E6%B4%B2%E8%A1%8C%E5%8A%A8 ，https://baike.baidu.com/en/item/Top%20Secret%20Mode/8050354

简中攻略站：
- delta.shopping S12 内容中心（S12 平衡调整里的干员名、地图、物品、货币）：https://delta.shopping/s12
- 游民星空 干员图鉴（红狼、牧羊人、骇爪等技能名）：https://www.gamersky.com/handbook/202409/1821669.shtml
- 游民星空 航天基地图文详解：https://www.gamersky.com/handbook/202407/1791226.shtml
- 游民星空 S10 互动地图更新：https://club.gamersky.com/activity/1573934
- 游侠网 S10 新内容（AZ3）：https://gl.ali213.net/html/2026-6/1785053.html
- 游侠手游 大红价格（S8）：https://m.ali213.net/news/gl2603/1759089.html
- 游侠手游 零号大坝大红点位：https://m.ali213.net/news/gl2505/1655315.html
- 液氮技能（知乎 / 3DM）：https://zhuanlan.zhihu.com/p/2047709859953615124 ，https://shouyou.3dmgame.com/gl/625633.html
- Boss 攻略（荣耀社区）：https://community-cn.honor.com/cngm/game/topicdetail/topicid-3705658979844096
- 网易 微光速览（野火技能）：https://m.163.com/dy/article/LD5AJKLO0546AIJW.html
- 百度百科 骇爪：https://baike.baidu.com/item/%E9%AA%87%E7%88%AA/65325813

## 3. 命名对照与取舍

### 干员（`角色`，全部 Hotword）

| 中文 | 英文 | 兵种 | 加入赛季 |
|---|---|---|---|
| 威龙 | Vyron | 突击 | 开服 |
| 红狼 | D-Wolf | 突击 | 开服 |
| 无名 | Nox | 突击 | S4 Eclipse Vigil |
| 疾风 | Tempest | 突击 | Break |
| 野火 | Martelo | 突击 | S12 Aurora |
| 蜂医 | Stinger | 支援 | 开服 |
| 蛊 | Toxik | 支援 | 开服 |
| 蝶 | Vlinder | 支援 | S8 Morphosis |
| 旅人 | Rover（军犬四叶 = Clover） | 支援 | S11 Reorientation |
| 牧羊人 | Shepherd | 工程 | 开服 |
| 乌鲁鲁 | Uluru | 工程 | 开服（活动） |
| 深蓝 | Sineva | 工程 | Starfall |
| 比特 | Gizmo | 工程 | S7 Ahsarah |
| 液氮 | N-Two | 工程 | S10 Meltdown |
| 骇爪 | Hackclaw | 侦察 | 开服 |
| 露娜 | Luna | 侦察 | 开服 |
| 银翼 | Raptor | 侦察 | War Ablaze |
| 回响 | Morse | 侦察 | S9 Echo |

中英对照方法：senseos 给出英文代号 + 本名，中文站给出中文代号 + 本名，用本名（王宇昊、凯·席尔瓦、罗伊·斯米、麦晓雯、卢克·埃弗利、莉娜·范德梅尔、罗温·沃尔什、加布里埃尔·默里尔……）对上。疾风 = Tempest、银翼 = Raptor、深蓝 = Sineva、无名 = Nox 是按加入赛季和技能（银翼带 Wing Cam 无人机）对上的，没找到同一页面直接并列中英名。

### 全面战场地图

| 中文（df.qq.com） | 英文（senseos / liquipedia） |
|---|---|
| 攀升 | Ascension |
| 临界点 | Threshold |
| 贯穿 | Shafted |
| 烬区 | Cracked |
| 堑壕战 | Trench Lines |
| 刀锋 | Knife Edge |
| 断轨 | Trainwreck |
| 风暴眼 | Cyclone |
| 金字塔 | Monument |
| 断层 | Fault |
| 余震 | Aftershock |
| 克劳狄斗兽场 | Coliseum |
| 摩格旧城区 | The Mog |
| 天际港 | Zenith Port |

- **烬区 / 断层的 En 故意写成 `Cracked map` / `Fault map`**：这两个英文地图名是常用词。术语表会把 En 和别名都喂给翻译模型，裸的 `Cracked` 会把「he's cracked」（通用包里的「破甲」）翻成「烬区」，`Fault` 会把「my fault」翻成地图名。
- 乌姆斯运河（Akh Canal）S12 已下架，没有收录。

### 其他取舍

- **覆盖通用包的两条**：`钥匙 key` 去掉 keycard 别名（房卡单列）；`毒气 gas` 用同一个 En 覆盖通用包的「毒圈 gas」——三角洲没有缩圈，gas 在这里指蛊的致盲毒气、毒气弹。AZ3 的辐射另立「辐射 radiation」。
- **难度**：常规 Normal（作为别名，没有单独收录）；**机密**取 En `Hard Operation`（senseos 写 AZ3「Supercritical's Hard Operation」），别名 Confidential / Classified（萌娘百科）/ Lockdown（未核实）；**绝密**取 `Top Secret`（百度百科英文版、senseos）。
- **哈夫克 Haavk** 发音接近 Havoc（全面战场的英文名），在 Note 里提醒。
- **大红 / 金色 / 紫色物品**：Garena 官方稀有度是 Grey/Green/Blue/Purple/Gold/Red，护甲和子弹也用 1–6 级同色，所以收了「五级甲 / 金甲」「红弹 / 金弹」这类玩家说法。
- 兵种只留了「工程兵 Engineer」「突击兵 assault class」「支援兵 support class」（单写 Assault / Support 会把 assault rifle、need support 误配），侦察兵没有收录。
- 没有给「突击 / 支援 / 工程 / 甲 / 头 / 弓」这类单字或两字常用词做中文别名，避免中译英时误配（例如「需要支援」）。
- 识别误听（Misheard）只放了不会误伤日常词的写法：没有把 Saeed 的误听写成 said、Toxik 写成 toxic、Reis 写成 race，因为这些是常用英文词，一旦成了术语会把正常句子翻坏。
- Hotword 65 个：干员、地图、Boss、哈夫币、曼德尔砖、安全箱、房卡、特勤处、总裁室、巴别塔、钻石皇后酒店、全面战场地图、主力枪（M4A1、K416、M7、ASh-12、AWM）等专有名词。

### 快查报点（Callouts）

38 条，只收游戏特有的：撤离 / 拉闸 / 大红 / 房卡 / Boss / 盾兵 / 无人机 / 毒气 / 人机 / 跑刀 / 红弹 / 六级甲；全面战场的坦克 / 直升机 / 战斗机 / 修车 / 重生信标 / A·B·C 点 / 占点；外加 `heal me`（蜂医、蝶）和 `clear`。通用包里的 cracked（破甲）在三角洲里是对的（有护甲耐久），没有取消。

## 4. 未核实 / 存疑

1. **机密、绝密的英文客户端写法**：Hard / Confidential / Classified / Lockdown / Top Secret / Forbidden 各有出处或只是常见说法，没在英文客户端里核对。
2. **战备值（loadout value）**、**丢包撤离**、**航空箱** 的英文客户端说法没查到（后两个已从词表删除，战备保留并在 Note 里注明）。
3. **赛伊德的怀表**：英文 Saeed's Pocket Watch 来自 timesaver，中文名是按英文推断的。「万足金条」写法未核实，Zh 用「金条」。
4. **虎蹲炮、巡飞弹、数据飞刀** 等技能的英文正式名：只收录了中英两边都能对上的技能（激素枪 Hive-Tech Pistol、破译器 Signal Decoder、闪光巡飞器 Flash Drone、侦察箭矢 detection arrow、声波陷阱 Sonic Trap、杜瓦冷罐 Cryo-Flask、盾式破障器 Ariete 等）。
5. **金字塔 = Monument**、**断层 = Fault** 是按赛季和含义推断的：中文站说两张图都是阿萨拉赛季加入，英文站说 Fault 是 War Ablaze 加入。
6. **AN94** 只在国服公告里看到，英文资料没查到，En 按枪型写成 AN-94。
7. 全面战场的**攻防 / 占领**模式英文名（Attack and Defend / Conquest）没核实。MH-33D 的「little bird」、CSV-35 的「Osprey」是按外形写的玩家叫法，未核实。
8. 长弓溪谷的**哈夫克雷达站**英文地名、**Transnova Station** 的中文名、航天基地「蓝室」英文名都没对上，雷达站和蓝室没有收录，火车撤离的 Note 里写了站名。
9. 枪名只收了常用的 30 把左右；腾龙（Tenglong）中文写法没在中文站逐字核实，已删除。
10. 回归语料还没有实际跑过（按要求没有调用付费接口），关键词是按能接受的多种正确译法写的，第一次跑 `GVT.Replay regress` 时可能需要放宽个别句子。
