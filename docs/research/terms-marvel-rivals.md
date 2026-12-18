# 漫威争锋（Marvel Rivals）术语调研

调研日期：2026-12-18（下列网页均在这一天访问）。产出：`src/GVT.Core/Terms/Packs/marvel-rivals.json`（150 条词，39 条报点，其中 4 条是取消继承），继承 `fps` 通用包；回归语料 `corpus/packs/marvel-rivals.en2zh.tsv`、`corpus/packs/marvel-rivals.zh2en.tsv`（各 15 句）。

## 1. 结论先行

- **英雄共 56 名**（15 捍卫者、27 决斗家、13 策略家，加上三种定位都能玩的死侍）。最新是 2026-12-11 第 11.5 赛季上线的**德古拉（Dracula，捍卫者）**。
- **2026 年新增 11 名**：死侍（1 月）、艾尔莎·血石（2 月）、白狐（3 月）、黑猫（4 月）、恶魔恐龙（5 月）、雷光眼 / Cyclops（6 月）、百光花火 / Jubilee（7 月，本名李千欢）、红兜帽 / The Hood（8 月）、格尔 / Gorr（9 月，“屠神者格尔”）、夜行者（11 月）、德古拉（12 月）。
- **定位**用国服官网叫法：捍卫者（Vanguard）、决斗家（Duelist）、策略家（Strategist）。不少第三方资料写“先锋 / 决斗者 / 战略家”，作别名。玩家口语另收了坦克、输出、奶。
- **大招**：收了开服 33 名英雄的大招（3DM 全英雄技能介绍），另收奇异博士传送门（法瑞拉五星阵）、火箭浣熊复活信标（便捷重生信标）、潘妮的穴蛛地雷、惩罚者机枪塔。
- **连携技能（team-up）** 第 9 赛季全面改版，官网列了 112 条，只收总称“连携技能”，不逐条收。
- **模式**：护送（Convoy）、占领（Domination）、汇流（Convergence，先占点再护送）。目标词：护送目标（payload / 车）、推车、目标点、占点、卡点 / 摸点、加时、检查点。
- **地图**收了 19 张：世界树之径、仙宫、新涩谷、蜘蛛岛、黄金之城、贾利亚神殿、共生地表、夏提厄冰山、中城区、中央公园、至圣所、克拉科、阿拉寇、天神遗骸、天都之心、沉思藏馆、曼哈顿下城、底比斯、神之坟场，加上区域名阿斯加德（Yggsgard）。

## 2. 参考来源

英雄官方中文名：
- 漫威争锋官网 连携技能页（56 名英雄名和 112 条连携技能）：https://marvelrivals.163.com/m/heroes/teamup.html
- 漫威争锋官网 英雄页（56 名英雄英文名、亚当术士技能）：https://marvelrivals.163.com/m/heroes/
- 官网新闻「百光花火」将于 7 月 10 日加入：https://marvelrivals.163.com/news/official/20260709/40182_1307153.html
- 3DM 第 9 赛季新闻：https://ol.3dmgame.com/news/202607/43164.html ；233 乐园 李千欢（百光花火）：https://www.233leyuan.com/post-detail/2076467833385730048

英雄名单与上线时间（英文）：
- rivalsheroes 全英雄：https://rivalsheroes.com/
- rivalsrandomizer 角色列表：https://rivalsrandomizer.org/marvel-rivals-characters-list
- ESTNN：https://estnn.com/marvel-rivals-characters-all-heroes-by-role-release-date/

技能 / 大招：
- 3DM《漫威争锋全英雄技能介绍》（33 页，每页一名开服英雄，键位 Q 即大招）：https://www.3dmgame.com/gl/3952426.html （其余为 `3952426_2.html` 到 `3952426_33.html`）
- 游侠网 全英雄技能介绍（冬兵页）：https://gl.ali213.net/html/2024-10/1533111_20.html
- 游侠网《全角色大招台词》：https://gl.ali213.net/html/2024-12/1568431.html
- 百度百科 暴风女（欧米茄风暴）：https://baike.baidu.com/item/%E6%9A%B4%E9%A3%8E%E5%A5%B3/65170262

地图与模式：
- 官网 地图预览「永恒之夜帝国：至圣所&中城区」：https://marvelrivals.163.com/news/official/20250109/40182_1205594.html
- 官网 地图预览「沉思藏馆」：https://marvelrivals.163.com/news/official/20260127/40182_1283879.html
- 官网 地图预览「昆仑：天都之心」：https://marvelrivals.163.com/news/official/20250925/40182_1261521.html
- 官网 媒体页（阿斯加德-世界树&仙宫、克林塔：共生地表 / 天神遗骸、九头蛇：夏提厄冰山、地狱火晚宴：克拉科 / 阿拉寇 等预览视频）：https://marvelrivals.163.com/media/
- 官方 B 站「神之坟场」：https://www.bilibili.com/video/BV1o4hn6PEPZ/
- 17173《下曼哈顿地图充满不实之处》：https://news.17173.com/content/04062026/232447760.shtml
- 游侠网 全地图：https://gl.ali213.net/html/2024-12/1569735.html ；九游 地图：https://www.9game.cn/news/10689492.html
- 英文地图与模式：https://marvelrivals.fandom.com/wiki/Maps ，https://rivalsheroes.com/maps ，https://dotesports.com/marvel/news/all-marvel-rivals-maps ，https://esports.gg/guides/marvel-rivals/every-marvel-rivals-map-explained-your-complete-2026-guide/
- NTGame 模式 / 地图（只作对照，地图表有明显错误）：https://ntgame.com/marvelrivals/modes/ ，https://ntgame.com/marvelrivals/maps/

## 3. 命名决定

- 英雄名一律用**国服官网连携技能页**的写法：浩克（不是绿巨人）、索尔（不是雷神）、曼蒂斯（不是螳螂女）、冰月花雪（不是露娜·斯诺）、潘妮·帕克、艾玛·弗斯特、魔剑客、冬兵、隐形女、凤凰女、小淘气（Rogue）、雷光眼（Cyclops）、红兜帽（The Hood）、格尔（Gorr）、百光花火（Jubilee）。攻略站常见的别名都放进 ZhAliases，方便听懂中国玩家的说法，但翻成中文时用官网名。
- **百光花火 / 李千欢**：官网新闻标题和技能效果用“百光花火”，连携页卡片写本名“李千欢”，Zh 用百光花火。
- **大招名**来自 3DM（标注为早期测试服数据）。英文名按游戏英文名。冬兵大招 3DM 作“石破天惊”，游侠网写“饕餮盛宴”——后者是毒液大招，判断游侠网标错。松鼠女大招原文“松鼠大军，必胜”，Zh 去掉逗号写“松鼠大军”。灵蝶大招原文“奥义：蝶影镜舞斩”，Zh 用“蝶影镜舞斩”。
- **索尔大招“雷霆之神”** 和官网“暴风女 + 索尔”的连携技能同名，本包只收大招。
- **魔剑客（Magik）** 读音同 magic，是普通词，不放进 Misheard，只写在 Note。
- **报点表**：
  - 取消继承 `loot`、`cracked`、`he's cracked`（漫威争锋没有搜刮和护甲，cracked 多指“这人很强”），取消 `pick me up`（没有倒地）。
  - `res me` / `revive me` 改成“复活我”（亚当术士、火箭浣熊能复活）。
  - 新增 on point、touch point、contest、on cart、push cart、overtime、ult 相关、need heals、group up、don't stagger、dive、peel、backline、team wipe 和几个常报的英雄大招。
- `cap` 没有作“占点”的英文别名：英文玩家说 Cap 多半指美国队长。

## 4. 待核实 / 不确定

- **大招和技能的中文名** 来自 2024 年测试服资料，正式服可能改过；2025 年后新增的 23 名英雄（神奇先生、隐形女、石头人、霹雳火、艾玛、奥创、凤凰女、刀锋战士、安吉拉、夜魔侠、牌皇、小淘气、死侍、艾尔莎、白狐、黑猫、恶魔恐龙、雷光眼、百光花火、红兜帽、格尔、夜行者、德古拉）都没收技能名。
- 惩罚者机枪塔的英文名（Vantage Point）是按记忆写的，没查到原文。
- **模式中文名**：资料里有“占领 / 控制 / 统治”“混合 / 汇流 / 融合”几种写法，没找到国服官网的正式写法。
- **地图对应**：黄金之城 = Birnin T'Challa、夏提厄冰山 = Hell's Heaven、世界树之径 = Yggdrasill Path 是按地图区域和模式推断的；世界树之径的完整中文名没在官网文本里看到。第 11 赛季新图 Incursion Point（18v18 模式）中文名没找到，没收。
- 连携技能英文名第 9 赛季改版后没有找到可靠中英对照，只收了总称。
