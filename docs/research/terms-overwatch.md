# 守望先锋（Overwatch）术语调研

调研日期：2026-12-22（下列网页均在这一天访问）。产出：社区包 `community/packs/overwatch.json`（205 条词，63 条报点，其中 4 条是取消继承），继承 `fps` 通用包；回归语料 `corpus/packs/overwatch.en2zh.tsv`、`corpus/packs/overwatch.zh2en.tsv`（各 16 句）。

## 1. 结论先行

- **游戏名**：2026-02 起去掉了“2”，中文《守望先锋》，英文 Overwatch；进程名 `Overwatch`。
- **英雄共 55 名**（15 重装、25 输出、15 支援；黑影在 2026-10 由输出改为支援）。2026 年新增：金驭、安燃、埃姆雷、瑞稀、飞天猫（2 月）、西拉、死怨、D.Mon（8 月）、血律（10 月）、哈德逊（12 月 9 日）。
- **竞技地图 31 张**：占领要点 7、运载目标 9、攻击/护送 8、机动推进 4、闪点作战 3。2026 年新图是霓虹枢纽（6 月）和格里姆火山（10 月）。
- **大招**：除金驭、瑞稀（资料页还没写）外，每名英雄都收了大招的国服中文名和英文名。
- 玩家报点大多用简称（nano、anti、suzu、lamp、grav、shatter、boop、peel），这些直译会错得离谱，是这个包最有用的部分。

## 2. 参考来源

- 春语实验室（英雄国服中文名、英文名、技能名、上线日期、职责，55 个英雄页）：https://overlab.cn/zh/wiki/hero/genji 等
- 国服官网 2026-10 补丁说明（“全新运载目标地图格里姆火山”）：https://ow.blizzard.cn/news/patch-notes/live/2026/10/
- 国服官网 2026-06 补丁说明（霓虹枢纽，攻击/护送）：https://ow.blizzard.cn/news/patch-notes/live/2026/06/
- 国服官网 第 17 赛季（阿特利斯）：https://ow.blizzard.cn/news/24206339/index.html
- Overwatch Wiki - Common Terms（英文外号、报点、缩写）：https://overwatch.weirdgloop.org/w/Common_Terms
- 地图名单与模式：https://overwatchmaps.gg/map-tier-list ，https://senseos.gg/guides/overwatch/maps/
- 地图中文名：灰机 wiki 首页的搜索摘要 https://overwatch.huijiwiki.com/ ，小黑盒 wiki https://api.xiaoheihe.cn/wiki/get_article_for_app/?article_id=92514&wiki_id=900000012&is_share=1 ，旅法师营地 https://www.iyingdi.com/tz/post/5522242
- 中文外号：https://www.zhihu.com/question/43586784 ，https://tieba.baidu.com/p/6212350767 ，https://ow.17173.com/content/05312016/115657803.shtml
- 黑影改为支援：https://news.17173.com/content/10082026/104456000.shtml

## 3. 命名决定

- 英雄名用国服名。例外是**美**：单字会误配“完美”“美国”，所以用“小美”。
- 官方技能名是单字的（源氏“斩 / 闪”、半藏“竜”、雾子“铃 / 狐”、禅雅塔“圣 / 乱”、拉玛刹“诛”）全部换成玩家说法（拔刀、反弹、放龙、铃铛、雾子大招、乱球……），官方名写在 Note 里。
- **麻醉镖**用玩家说的“睡针”。
- 模式的英文名是 Control、Push、Escort、Hybrid，都是普通词，写成 “Control mode”“Push mode” 等。直接写 Push 会顶掉通用包的“压上去”。
- 不收的英文简称：`sleep`（去睡觉）、`window`（窗户）、`beat`（打赢）、`rat`（通用包里是蹲点的人）、`cat`、`doc`。
- 普通词当外号的英雄（Wrecking Ball 的 Ball / Hamster、Junker Queen 的 Queen、Echo、Jetpack Cat、Mei）不当识别热词，免得把发音相近的词改过来。
- `cracked` 在这里多指打得猛或残血，取消通用包的“破甲”。

## 4. 实测

用真实接口跑（qwen3.8-flash）：32 句 × 3 次，误译 2.1%。不稳定的是 “I got slept, somebody wake me up”，有时翻成“谁来救我一下”。

## 5. 待核实

- 金驭、瑞稀的技能中文名（资料页缺）。
- “不死灯”“大吸”“挂乱”“毛妹大招”等中文俗称来自老帖和玩家习惯，没有 2026 年的来源。
- 没有真人在游戏里验证过识别效果。
