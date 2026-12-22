# 彩虹六号：围攻（Rainbow Six Siege）术语调研

调研日期：2026-12-22（下列网页均在这一天访问）。产出：社区包 `community/packs/rainbow6.json`（186 条词，61 条报点，其中 3 条是取消继承），继承 `fps` 通用包；回归语料 `corpus/packs/rainbow6.en2zh.tsv`、`corpus/packs/rainbow6.zh2en.tsv`（各 16 句）。

## 1. 结论先行

- **干员 78 名**，育碧简中官网也直接写英文代号，中文玩家同样多数念英文，再加一批外号。最新两名是 Solid Snake（2026-03）和 Noor（2026-09）；2026-12 的“心跳信号”行动没有新干员，Doc 重做成“电愈监护仪”。
- **两种写法**：
  - 外号比英文名还通用的，中文用外号：大锤、热切、大盾、闪盾、火花、女武神、女鬼、机枪哥、耶格、班迪、电盾、雷鸟。
  - 其余译文保留英文代号，中文外号放进别名（水切→Ace、美羊羊→Dokkaebi、水鬼→Nøkk、刘醒→Lesion）。
- **地图**收 21 张。House、Tower、Close Quarter 没收：都是普通词，会把“在房子里”翻成地图名。
- **进程名**：`RainbowSix`、`RainbowSix_Vulkan`、`RainbowSix_DX11`。

## 2. 参考来源

- 育碧官网 干员名单与专属装置（英文，78 名）：https://www.ubisoft.com/en-us/game/rainbow-six/siege/game-info/operators
- 育碧官网 地图名单：https://www.ubisoft.com/en-us/game/rainbow-six/siege/game-info/maps
- 育碧简中官网 赛季页（链光器、装甲板发射器、孤子雷达、荷鲁斯之枪、电愈监护仪、牙刃壁障、倒刺铁丝网、机动护盾、观测干扰器）：https://zh-cn.ubisoft.com/r6s/seasons ，子页 `/highstakes` `/prepphase` `/silenthunt` `/splitfire` `/vitalsignal`
- 育碧简中官网 永夜安港实验室：https://zh-cn.ubisoft.com/r6s/map?name=nighthaven-labs
- 干员外号：搞趣网新手指南（2024-03，最全）https://m.gao7.com/news/1112856.shtm ，游民星空 https://www.gamersky.com/handbook/201901/1142961_3.shtml ，知乎 https://zhuanlan.zhihu.com/p/510427422 、https://zhuanlan.zhihu.com/p/650991131 、https://zhuanlan.zhihu.com/p/481045720
- 地图中文名：18183 https://m.18183.com/gonglue/202302/4412583.html ，中文维基百科搜索摘要（虎穴狼巢、翡翠原）
- 英文术语：https://r6siegecenter.com/about-r6siege/lexicon/ ，https://theglobalgaming.com/gaming/abbreviation-meaning-dictionary-rainbow-six-siege ，https://jynx.app/blog/r6-siege-communication-guide.html

## 3. 命名决定

- **没收的干员名**：Smoke、Mute、Zero、Sens。它们也是报点常用词（扔烟、静音、零、灵敏度），收了会把 “throw a smoke” 翻成人名。只收他们的装置：毒气、干扰器。
- **小车**：通用包里 `drone` = 无人机（UAV），这里改成“小车”。
- **毒气**：通用包里 `gas` = 毒圈，这里改成 Smoke 的毒气。
- **电箱**英文用 `battery`。写成 `Bandit battery` 时，“电箱还在”会被翻成 “Bandit's still up”（人还活着）。
- **下包 / 拆包**：游戏里进攻方放的是拆弹器（defuser），防守方去破坏它。玩家照样说下包、拆包，英文用 plant / disable the defuser。
- `cracked` 取消通用包的“破甲”。

## 4. 实测

用真实接口跑（qwen3.8-flash）：32 句 × 3 次，误译 1.0%。

## 5. 待核实

- 活板门（hatch）的玩家叫法，别名里的“天窗”“地板门”没有找到来源。
- Sentry、Skopós、Rauora、Denari、Noor、Striker 没找到中文外号。
- Calypso Casino 没找到官方中文名，保留英文。
- 房间名只收了各图通用的（主楼梯、地下室、车库、厨房、服务器房），每张图自己的点位没收。
- 没有真人在游戏里验证过识别效果。
