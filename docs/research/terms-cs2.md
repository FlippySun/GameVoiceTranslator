# CS2（反恐精英 2）术语调研

调研日期：2026-12-18（下列网页均在这一天访问）。产出：`src/GVT.Core/Terms/Packs/cs2.json`（145 条词，56 条报点），继承 `fps` 通用包；回归语料 `corpus/packs/cs2.en2zh.tsv`、`corpus/packs/cs2.zh2en.tsv`（各 14 句）。

## 1. 结论先行

- **现役地图（Active Duty）**，自 2026-07（优先模式第五赛季）起没变过：炙热沙城2（Dust II）、荒漠迷城（Mirage）、炼狱小镇（Inferno）、核子危机（Nuke）、远古遗迹（Ancient）、阿努比斯（Anubis）、死城之谜（Cache）。
  - 2026-01-21：阿努比斯回到现役，列车停放站（Train）移出。
  - 2026-04-29：Cache 用 Source 2 重制回归；2026-07 替换死亡游乐园（Overpass）进入现役。国内俗称“叉车”。
  - 2026-11-17：古堡激战（Cobblestone）加进休闲/竞技/搭档等模式，**不在现役**。
  - 非现役但还能玩的图（Overpass、Train、Vertigo、Cobblestone）也收了，方便队友聊到时不被直译。
- **国服报点**的通用规则：大路叫“X大”（A大），小路叫“X小”（A小、B小），出生点叫“警家 / 匪家”，T 方出口叫“匪口”。具体到图的叫法各图不统一，同一个中文名在不同图指不同位置（见第 4 节）。
- **枪名**：简中客户端里 AK-47、M4A4、M4A1-S、AWP、SSG 08、Glock-18、USP-S、MP9、P90 等保留英文，按 `KeepOriginal` 处理；有通行中文名的用中文：沙漠之鹰（沙鹰）、FN57、加利尔 AR（咖喱）、法玛斯、新星、截短霰弹枪、内格夫、PP-野牛、双持贝瑞塔、电击枪。
- **经济**：经济局（eco）、强起（force buy）、全起（full buy）、半起（half buy）、保枪（save）、手枪局、连败补偿。
- **道具**：烟雾弹（smoke）、闪光弹（flash）、燃烧弹/燃烧瓶（molly / incendiary）、手雷（HE）、诱饵弹、瞬爆闪（pop flash）、单向烟（one-way）。

## 2. 参考来源

地图池：
- 地图池变化史：https://gamertagmythras.com/blog/counter-strike-2/cs2-active-duty-map-pool-history
- ProSettings 地图池（2026-11 更新）：https://prosettings.net/blog/cs2-maps/
- 维基百科：https://en.wikipedia.org/wiki/List_of_competitive_Counter-Strike_maps
- Cache 回归（中文名“死城之谜”）：https://news.17173.com/content/04292026/100025414.shtml ，https://csgo.5eplay.com/article/2604290m6gje ，https://news.zhibo8.com/game/2026-06-23/6a39b0d8b10c6native.htm

报点（中文）：
- B站《【中英报点】炙热沙城2 Dust II 2022》（中英对照，最有用）：https://www.bilibili.com/opus/628245924619613945
- 什么值得买《CS2报点教学——炙热沙城2》：https://post.smzdm.com/p/ad75qzgz/
- 17173《CS:GO 新手超详细报点教学-荒漠迷城》：https://csgo.17173.com/content/03092024/161632932.shtml （B站原文 https://www.bilibili.com/read/cv22747602/ ）
- caseway 炼狱小镇 / 核子危机 / 远古遗迹点位（中文版，2026-11）：https://caseway.net/blog/zh/inferno-callouts-cs2 ，https://caseway.net/blog/zh/nuke-callouts-cs2 ，https://caseway.net/blog/zh/ancient-callouts-cs2
- B站《CS2地图点位报点大全》（2026-05 更新，内容是图片，只用来核对地图中文名）：https://www.bilibili.com/opus/962952275040403475

武器：
- Steam 指南《世界上最全的CS2指令大全》（武器中文名 ↔ 控制台代码）：https://steamcommunity.com/sharedfiles/filedetails/?id=2535189061
- 哔哩哔哩 CSGO WIKI 武器概览：https://wiki.biligame.com/csgo/%E6%AD%A6%E5%99%A8%E6%A6%82%E8%A7%88
- 灰机 wiki 武器：https://csgo.huijiwiki.com/wiki/%E6%AD%A6%E5%99%A8
- 知乎（鸟狙、沙鹰等俗称）：https://www.zhihu.com/question/312078248

## 3. 命名决定

- **只放 CS2 特有的词**。通用的方位、换弹、掩护、绕后报点等在 `fps` 包里，没有重复；`fps` 里“大狙 → sniper”保留，所以 AWP 词条不再加“大狙”别名，避免一个中文对两个英文。
- **报点表里取消了三条继承项**：`loot`（CS2 没有舔包）、`cracked` / `he's cracked`（CS 里多指“这人很强”，也可能指残血，交给模型按上下文翻）。
- **单个普通英文词不做地图专名的别名**：`window`、`stairs`、`outside`、`main`、`apps` 在不同图指不同位置，所以 VIP 用 `mid window`、跳台用 `A stairs`，B二楼 / 匪二楼分别用 `B apps` / `T apps`。
- **ramp → 斜坡**，“铁板”（核子危机的 ramp）作中文别名；**heaven → 天堂**，“三楼”（核子危机）作中文别名。
- **connector → 连接**（按任务给的国服习惯）。17173 的 Mirage 报点把 connector 叫“拱门”，把 VIP 外的 jungle 叫“连接”，说法不统一；“拱门”留给炼狱小镇的 arch。
- **trade → 换掉**：国服口语也说“补枪”，但 `fps` 包里“补枪”已经对应 finish him，同名会互相覆盖。
- **M4A1-S 不收“A1”别名**：荒漠迷城有个点位就叫 A1。单说 M4 可能指两把枪，也不收。
- **suicide → 暗道（自杀位）**：防止被直译成“自杀”。
- **炸弹**：Zh 用“炸弹”，别名 C4；口语的“包”是单字，容易误配“背包 / 包点”，只写在 Note 里，下包 / 拆包 / 带包的另立词条。
- 热词只给地图名、枪名、A大 / A小 / B小 / 警家 / 匪家 / 香蕉道 / 甜甜圈这类游戏专名；中路、连接、超市、厨房等普通词不设热词。

## 4. 待核实 / 不确定

- **列车停放站（Train）、古堡激战（Cobblestone）** 的中文名沿用 CS:GO 国服，没在 2026 年的资料里再核对。
- **方格房（Cache 的 checkers）** 只在 caseway 一个来源看到；Cache 其他点位（highway、sunroom 等）没查到可靠中文叫法，没收。
- **阿努比斯** 的点位中文叫法没查到可靠文字来源（caseway 页面 404，B站是图片），只收了地图名。
- caseway 的中文页像是从俄文版翻过来的，个别叫法（例如把 2nd mid 叫“侧道”）国服不常用，只采用了和其他来源一致的：香蕉道、拱门、书房、墓地、匪二楼、阳台、匪厅、铁门、黄房、山上、大仓、K1、甜甜圈、遗迹。
- **同一个中文名在不同图指不同位置**：匪口（炼狱小镇 T ramp / 远古遗迹 elbow）、跳台（荒漠迷城 A stairs / 远古遗迹 heaven）、大坑（炼狱小镇 A 点 / 炙热沙城 A大）。词条按最常见的一个写，Note 里说明。
- `lobby → 匪厅`（核子危机）也可能被队友用来说“游戏大厅”；`secret → K1` 只在核子危机成立。
- “咖喱”（Galil）、“连狙”（SCAR-20 / G3SG1）、“钳子”（拆弹器）是玩家俗称，来源是论坛和常识，不是官方名。
