# 无畏契约（VALORANT）术语调研

调研日期：2026-12-18（下列网页均在这一天访问）。产出：`src/GVT.Core/Terms/Packs/valorant.json`（231 条词，49 条报点），继承 `fps` 通用包；回归语料 `corpus/packs/valorant.en2zh.tsv`、`corpus/packs/valorant.zh2en.tsv`（各 15 句）。

## 1. 结论先行

- **特工共 30 名**（9 决斗、7 先锋、7 控场、7 哨卫）。2026 年新增两名：
  - **迷核（Miks）**：控场，2026-03 随 12.05 上线，来自克罗地亚，第一个能治疗队友的控场。技能：电音脉冲（M-pulse）、共振谐律（Harmonize）、声波帷幕（Waveform）、大招音脉强袭（Bassquake）。
  - **遐思（Hush）**：决斗，2026-10-27 随 13.09 上线，来自广东，念力系。技能：身随念动（Flow）、灵光一念（Flashbulb）、念落星移（Displacement）、大招万念皆空（Suspension），被动念力（Telekinesis）。
  - 截至 13.11（2026-12-01，年内最后一个版本）没有第 31 名特工。
- **竞技图池（V26 第六幕，13.08 起）**：幽邃地窟（Abyss）、源工重镇（Bind）、盐海矿镇（Corrode）、隐世修所（Haven）、莲华古城（Lotus）、天枢云阙（Summit）、日落之城（Sunset）。
  - 天枢云阙（Summit）是 2026-06 上线的第 13 张地图，张家界主题，第一张中国地图。
  - 不在竞技图池的：亚海悬城（Ascent）、霓虹町（Split）、微风岛屿（Breeze）、裂变峡谷（Fracture）、深海明珠（Pearl）、森寒冬港（Icebox）。
- **武器**用官方简中名（不保留英文）：标配、短炮、狂怒、鬼魅、追猎（Bandit）、正义、蜂刺、骇灵、雄鹿、判官、獠犬、戍卫、幻影、狂徒（Vandal）、悍狼（Warden，2026 新步枪）、飞将、莽侠、冥驹（Operator）、战神、奥丁。护甲：轻型护甲、重型护甲、再生护甲。
- **玩法词**：爆能器（spike，口语“包”）、下包、拆包、假拆、大招、能量球、进攻方 / 防守方、攻生 / 守生、A大 / B大 / C长、连接、天堂，经济局 / 强起 / 全起 / 半起 / 保枪。

## 2. 参考来源

特工、技能、地图、武器的官方简中名：
- valorant-api.com（数据取自游戏文件，`language=zh-CN`，数据版本 13.11）：https://valorant-api.com/v1/agents?isPlayableCharacter=true&language=zh-CN ，https://valorant-api.com/v1/maps?language=zh-CN ，https://valorant-api.com/v1/weapons?language=zh-CN ，https://valorant-api.com/v1/gear?language=zh-CN （和 `language=en-US` 按 uuid 对照）
- 无畏契约资料站 特工列表（13.11，用来交叉核对 zh-CN 名字和国服一致）：https://valoranthub.icu/agents/
- 无畏契约官方新手站：https://val.qq.com/act/a20250102NewUserGuide/page1_1.html

新特工 / 新地图：
- 遐思：腾讯新闻 https://news.qq.com/rain/a/20261020A0BBGV00 ，游民星空 https://club.gamersky.com/activity/1605692?club=206 ，新浪 https://k.sina.com.cn/article_7879776328_1d5abd84806802fdo8.html ，百度百科 https://baike.baidu.com/item/%E9%81%90%E6%80%9D/69440220
- 迷核：电狐游戏网 https://news.dianhv.com/archives/275 ，搜狐 https://www.sohu.com/a/997336620_121124868
- 英文：https://www.strafe.com/articles/read/every-valorant-agent-release-date/ ，https://en.wikipedia.org/wiki/Valorant_Masters_Santiago_2026
- 天枢云阙：腾讯新闻 https://news.qq.com/rain/a/20260622A0BP7000 ，17173 https://news.17173.com/content/06212026/213758679.shtml

图池：
- https://valorantmaps.gg/rotation ，https://www.strafe.com/articles/read/valorant-active-map-pool/ ，https://dotesports.com/valorant/news/valorants-competitive-map-pool-rotation-explained

报点与术语：
- B站《无畏契约地图报点全解》（X大 / X小 / 连接 / 二楼 / VIP 等通用规则）：https://www.bilibili.com/opus/1080880725417263124
- 游侠网《无畏契约 a大a小什么意思》：https://gl.ali213.net/html/2023-7/1098957.html
- 搜狐《好记好用的无畏契约热门地图点位》（攻生 / 守生 / A绕 / B绕）：https://m.sohu.com/a/1042192164_122678782
- 腾讯频道 无畏契约官方频道（源工重镇 A 点“天堂”）：https://pd.qq.com/g/8bi2h5u02q/post/B_55fd526753990c001441152199501820850X60
- B站 国际服英文报点 / 名词术语（heaven → 二楼，旧译名劫境之地）：https://www.bilibili.com/opus/782925714561171472
- 瓦罗岛 英文术语百科：https://waluodao.com/term/

## 3. 命名决定

- 特工、技能、地图、武器名一律取 **valorant-api 的 zh-CN 文本**。抽查和国服资料完全一致：遐思四个技能名和腾讯新闻 / 新浪一致，迷核技能名和手游官网一致，地图名和无畏契约资料站一致（隐世修所、源工重镇、天枢云阙）。
- 技能 Note 只写“某某技能 / 大招”和一句作用，**不写按键（C/Q/E/X）**：API 的 slot 和实际按键不完全对应（例如不死鸟）。
- 技能英文别名用“特工名 + 俗称”的写法（`Sova dart`、`Viper wall`、`KJ ult`、`Omen TP`），不用单独的 `eye`、`wall`、`TP`：这些词在几个特工之间重复。
- **零（Cypher）** 官方名是单字，翻译时会被“零点”之类误配到，不设中文热词，Note 里说明。
- **K/O** 官方简中名就是 K/O，Zh 不含汉字，但它不是 `KeepOriginal`（中文里显示 K/O，不是 KAY/O）。
- **迷核（Miks）** 英文读音同 mix，只把 Micks 放进 Misheard；mix 是普通词，只写在 Note。
- **天堂（heaven）**：国服也说“二楼”，但 `fps` 包里“二楼”已对应 second floor，所以 Zh 用“天堂”。
- 报点表：`res me` 改成“复活我”（贤者 / 暮蝶有复活）；取消继承的 `loot`、`cracked`、`he's cracked`（无畏契约里 cracked 多指“这人很强”）。
- 大狙 / 冥驹：`fps` 里“大狙 → sniper”保留，冥驹不再加“大狙”别名；报点表里 `he has op` → “他有大狙”。
- 词条数（231）比其他包多：30 名特工加上他们的 120 个技能就占了 150 条，全部保留，方便队友说技能名时不被直译（如 Lockdown 不会译成“封城”）。

## 4. 待核实 / 不确定

- **国服 / 国际服名字是否完全一致**：valorant-api 的 zh-CN 是国际服客户端的简体中文；和国服资料抽查一致，但没逐条在国服客户端里核对。源工重镇在旧国际服叫“劫境之地”，已作别名。
- **壹决 Double Tap** 的 zh-CN 名是“战斗心流”，被动 Focus 也叫“战斗心流”，疑似数据重名；词条按 Double Tap 收。
- **遐思**：搜到的一篇新浪视频摘要说她能复制队友技能、穿墙翻滚，和官方说明不符，没采用。
- **迷核大招**效果描述（致盲 / 致聋、击退）各家说法不一，只收了名字。
- **传送门（源工重镇 teleporter）** 是中文自译，没找到国服报点来源。
- 各图的细分点位（Ascent 的 market / tree、Bind 的 hookah / showers、Haven 的 garage、Lotus 的 rubble、Summit 的新点位）没找到可靠中文文字来源，没收；只收了通用的 A大 / A小 / 中路 / 连接 / 天堂 / 攻生 / 守生。
- 经济里的 bonus round（奖励局 / 保枪局）国服叫法没查实，没收。
