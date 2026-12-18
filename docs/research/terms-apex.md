# Apex 英雄（Apex Legends）术语调研

调研日期：2026-12-18（下列网页均在这一天访问）。产出：`src/GVT.Core/Terms/Packs/apex.json`（180 条词，41 条报点），继承 `fps` 通用包；回归语料 `corpus/packs/apex.en2zh.tsv`、`corpus/packs/apex.zh2en.tsv`（各 15 句）。

## 1. 结论先行

- **传奇共 28 名**（截至第 31 赛季“破译天机 / Cipher”，2026-11-04 开始）。2025–2026 年新增两名：
  - **琉雀 / 雀影（Sparrow）**：侦察，第 25 赛季“金童降世”（2025-05）。
  - **艾克塞尔（Axle）**：游击，第 29 赛季“超频风暴 / Overclocked”（2026-05-05），赛车手，被动是滑铲漂移。
  - EA 2026 路线图说下一个新传奇在第 32 赛季（2027 年），所以年底没有第 29 名。
- **传奇职业**：突击、游击、侦察、支援、控制（游民星空图鉴的写法）。
- **地图**：诸王峡谷、世界边缘（也写“世界尽头”）、奥林匹斯、风暴点、残月、电力区域（第 22 赛季）。常报地点只收了世界边缘的碎片、天钩、震中、收割机、国会城、岩浆虹吸管，以及诸王峡谷的骷髅镇。
- **武器 29 把**，名字取游民星空 APEX 图鉴（简中）：猎兽冲锋枪、CAR 冲锋枪、R99 冲锋枪、专注轻机枪、R-301 突击步枪、VK-47 平行步枪、L-STAR、电能冲锋枪、M600 喷火轻机枪、哈沃克步枪、复仇女神、转换者冲锋枪、赫姆洛克突击步枪、P2020、RE-45、EVA-8、暴走轻机枪、莫桑比克、辅助手枪（小帮手 / Wingman）、G7 侦查枪、敖犬霰弹枪、充能步枪、克雷贝尔、和平捍卫者、波塞克复合弓、三重式狙击枪、长弓精确步枪、30-30 连发枪、哨兵狙击步枪。L-STAR、EVA-8、RE-45、P2020 中文里也写英文，设为 `KeepOriginal`。
- **护甲与道具**：白 / 蓝 / 紫 / 金 / 红甲、进化护甲（evo）、击倒护盾、头盔；护盾电池（大电，bat）、小电（cell）、大药（med kit）、小药（syringe）、凤凰包；电弧星、铝热剂、碎片手雷；五种弹药；扩容弹匣、枪托、瞄准镜、数字威胁。
- **玩法与报点**：旗帜卡（banner）、重生信标 / 移动重生信标、复活队友（respawn）和拉人（res）分开、死亡之箱（盒子）、换甲、毒圈（ring）、圈边、空投、跳伞长、热区、重新部署气球、复制器、侦察信标、击杀王、冠军队伍、满编、灭队、beamed（被打残）、thirst（补人，通用包已有）、third party（劝架，通用包已有）。

## 2. 参考来源

传奇名单与简中名：
- 维基百科 zh-cn《Apex 英雄》（角色表、赛季表、地图）：https://zh.wikipedia.org/zh-cn/Apex_%E8%8B%B1%E9%9B%84
- 游民星空 APEX 图鉴 传奇列表（28 名，含“琉雀”“艾克塞尔”）：https://www.gamersky.com/tools/apexwiki/list.html?kind=legend&filter=%E5%85%A8%E9%83%A8
- 游民星空 APEX 图鉴 导线管详情（辐能转移 / 能量封锁）：https://www.gamersky.com/tools/apexwiki/detail.html?kind=legend&id=9951972
- NTGame 传奇列表（只作对照，名字像机翻，没采用）：https://ntgame.com/apexlegends/characters/

新传奇 / 赛季：
- EA《Apex Legends: The Road Ahead》2026 路线图：https://www.ea.com/en/games/apex-legends/apex-legends/news/2026-roadmap
- esports.gg 第 29 赛季更新说明：https://esports.gg/news/apex-legends/apex-legends-season-29-patch-notes-axle-in-overclocked-twin-razors-mythic-and-more/
- EA 繁中官网（艾瑟兒）：https://www.ea.com/zh-tw/news/apex-legends-s29-meet-axle
- 4Gamers（艾瑟兒）：https://www.4gamers.com.tw/news/detail/78834/apex-legend-season-29-update-new-legend-axle-and-death-box-respawn
- 233 乐园 设计师日志转载（阿克塞尔）：https://www.233leyuan.com/post-detail/2052833449021206528
- 游侠网（艾克赛尔）：https://gl.ali213.net/html/2026-4/1768789.html
- 17173（玩家自译“轴锋”）：https://news.17173.com/content/04292026/094025916.shtml
- EA 繁中官网（雀影）：https://ea.com/zh-hant/games/apex-legends/apex-legends/news/introducing-sparrow
- 4Gamers（雀影）：https://www.4gamers.com.tw/news/detail/71495/apex-legend-season-25-update-new-legend-sparrow
- 虎牙（雀影，也叫琉雀）：https://np.huya.com/news/new_articles/282/4.html
- 巴哈姆特（變幻）：https://gnn.gamer.com.tw/detail.php?sn=267380

技能名：
- 搜狐《8 大英雄介绍》（维度裂隙、踏入虚空、防御性轰炸、保护圆顶、狩猎野兽、雷声滚滚、滑索枪）：https://www.sohu.com/a/294899091_623094
- bilibili《八大英雄技能解释》：https://www.bilibili.com/opus/228048628685311780
- 搜狐《APEX 十七赛季传奇调整》（卡特莉丝 黑暗蔽幕）：https://www.sohu.com/a/682676400_120784280
- 游民星空《新英雄“弹道”强度与技能解析》（吹哨者、暴风雨）：https://ol.gamersky.com/news/202305/1600016.shtml
- 搞趣网 导线管技能：https://m.gao7.com/news/1077557.shtm ；搞趣网 变幻技能（虚空通道、虚空连接，上线前资料）：https://m.gao7.com/news/1115061.shtm

武器：
- 游民星空 APEX 图鉴 武器列表（29 把）：https://www.gamersky.com/tools/apexwiki/list.html?kind=weapon&filter=%E5%85%A8%E9%83%A8
- 百度贴吧《apex 各种枪械的英文名》（辅助手枪 = Wingman 等）：https://tieba.baidu.com/p/7910375625

地点：
- 小黑盒 wiki 世界边缘（天钩、震中、收割机、国会城、岩浆虹吸管）：https://api.xiaoheihe.cn/wiki/get_article_for_app/?article_id=9428530&wiki_id=900000058
- BWIKI 世界尽头（搜索摘要可见，直接访问返回 500）：https://wiki.biligame.com/apex/%E4%B8%96%E7%95%8C%E8%BE%B9%E7%BC%98

## 3. 命名决定

- 传奇名以**维基百科 zh-cn 角色表 + 游民星空图鉴**为准，两边对 1–24 号完全一致（寻血猎犬、直布罗陀、命脉……卡特莉丝、弹道）。
- **导线管（Conduit）**：维基角色表写“导管”，赛季表和游民星空、百度百科写“导线管”，Zh 用导线管，“导管”作别名。
- **琉雀 / 雀影（Sparrow）**：繁中官方是“雀影”；简中图鉴和维基赛季表是“琉雀”。Zh 用琉雀，雀影作别名。
- **艾克塞尔（Axle）**：简中写法不统一（艾克塞尔 / 艾克赛尔 / 阿克塞尔 / 艾瑟儿），繁中官方“艾瑟兒”。Zh 用游民星空图鉴的“艾克塞尔”，其余作别名。
- **技能**只收常被报出来的战术技能和大招（每名传奇 0–2 个），不追求全。英文玩家多说“传奇名 + ult / 俗称”，所以英文别名统一加上 `Wraith portal`、`Gibby dome`、`Bang ult` 这样的写法。
- 官方简中技能名能查到的直接用（维度裂隙、保护圆顶、狩猎野兽、黑暗蔽幕、辐能转移、能量封锁、吹哨者、虚空通道……）；查不到或官方名是普通词的，Zh 用玩家说法：
  - 希尔大招官方名疑为“展示”、弹道大招官方名“暴风雨”，都是日常词，当 Zh 会把正常中文误译成技能名，所以 Zh 用“希尔大招”“弹道大招”，官方名写在 Note。
  - 暴雷火圈、瓦尔基里起飞、幻象分身、钻头、电网、班加罗尔烟同理，是玩家口语，Note 标了“待核实”。
- **命脉大招**英文叫 Care Package，和空投同名，没有收，避免同一个英文对两个中文。
- **gas / ring**：通用包里“毒圈 = gas”。Apex 英文里 gas 多指侵蚀的毒气，毒圈说 ring，所以本包用 `毒气 = gas`、`毒圈 = ring` 覆盖了通用包那一条。
- **复活**分两种：`res`（拉人，扶起倒地的）和 `respawn`（用旗帜卡在重生信标复活死掉的）。
- **护盾电池 / 小电**：英文玩家说 bat / cell，中文说大电 / 小电。
- **R99、R-301、CAR、G7、30-30** 中文名带“冲锋枪 / 突击步枪”等汉字，不设 `KeepOriginal`；数字简称作别名。
- 报点表沿用通用包的 cracked（Apex 里就是破甲）、one shot、lit、loot。新增 beamed、knocked one、thirst him、third partied、grab my banner、ring closing、need bats / cells、full squad、gibby dome 等。

## 4. 待核实 / 不确定

- **琉雀 / 雀影、艾克塞尔** 的简中客户端正式名没找到 EA 简中官方页面确认。
- 大部分技能的官方简中名只来自 2019–2024 年的媒体文章，后面重做过的传奇（亡灵、寻血猎犬第 30 赛季重做、密客）可能改名；亡灵、琉雀、艾克塞尔没收技能。
- 寻血猎犬战术技能（Eye of the Allfather）旧文作“上帝之眼”，现名不确定，Zh 用“猎犬扫描”。
- 黑市（罗芭大招）完整名、希拉（兰伯特大招）、增幅掩体、城堡之墙、狙击标记、集束炸弹、复制器、侦察信标 的简中名待核实。
- 能量武器第 30 赛季起“自带可再生弹匣”只见于 NTGame，没在官方说明里核实。
- 地点只收了世界边缘和诸王峡谷最常见的几处；碎片、骷髅镇是玩家通称，没找到官方简中文本；风暴点、奥林匹斯、残月、电力区域的地点没收。
- 游民星空图鉴、BWIKI 的传奇详情页需要脚本加载，没能逐个读取技能名。
