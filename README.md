<div align="center">

<img src="src/GVT.App/Assets/app.png" width="96" alt="游戏双译图标"/>

# 游戏双译 · GameVoiceTranslator

**游戏内实时双向语音翻译，中、英、日、韩、俄任意方向：比如你说中文，队友听到英文；队友说日语，你在耳机里听到中文，游戏音效照常。**

[![CI](https://github.com/FlippySun/GameVoiceTranslator/actions/workflows/ci.yml/badge.svg)](https://github.com/FlippySun/GameVoiceTranslator/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/FlippySun/GameVoiceTranslator?label=%E4%B8%8B%E8%BD%BD)](https://github.com/FlippySun/GameVoiceTranslator/releases/latest)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

[下载](#下载与安装) · [快速开始](#三步开始) · [功能](#功能) · [常见问题](#常见问题) · [已知问题](#已知问题) · [参与开发](#参与开发) · [English](#english)

<img src="docs/images/home.png" width="820" alt="控制台"/>

</div>

---

## 功能

- **中英日韩俄任意方向**：你说什么、队友听到什么、队友说什么、你听什么，四项分开选，控制台和托盘里随时换。语种相同的方向不翻译也不合成：按住说话直接发原声，队友的话只记录、显示文字。
- **双向同声翻译**：按住说话键说话，队友在游戏语音里听到他们那种语言的自然口语；队友说话，你在耳机里听到翻译，同时保留压低的原声，不影响听脚步、枪声。队友每句话自动判断语种，中英混着说也能用。
- **像真人说话，不像机翻**：翻译时把意思和语气用对方母语玩家真会说的话说出来，而不是逐字对应；“翻译风格”可选快 / 均衡 / 自然（默认，最像真人，每句约 0.75 秒）。
- **说错了来得及撤回**：说话过程中浮窗显示识别到的话（已确认的正常显示，还可能变的部分淡色显示）；松开后发现不对，快速双击按住说话键就能取消，译音默认等 0.5 秒才发出，浮窗有倒计时。
- **玩哪个游戏就自动用哪个术语包**：认出你正在玩的游戏就自动换成对应的术语包，自己手动选过的听你的。内置使命召唤（DMZ / 多人）、三角洲行动、CS2、无畏契约、Apex 英雄、绝地求生、漫威争锋 7 个游戏的术语包（每个 145–250 个专有名词和黑话，带中、英、日、韩、俄叫法，枪名保留英文），“社区术语包”里可以下载守望先锋、彩虹六号：围攻。术语同时用于识别热词和翻译约束；“术语”页可以改写、屏蔽、添加自己的词，导入导出术语包；在对话记录里改正过的词，经你同意后可以一键提交给开发者改进内置术语包。
- **更快听到队友**：队友一停顿就先翻译、先合成，说完和预想的一样就直接播；left、behind、one shot 这类短报点（日语、韩语、俄语的常用报点也在内）直接查表，不等大模型。
- **队友叫你、问你时提醒**：队友叫你的名字、问你或请你帮忙时，播报前先响一声，这句在对话和浮窗里高亮。在“术语 → 我和队友”填上游戏 ID 和你那种语言的叫法，名字在翻译里保留原样。
- **本局总结**：停止翻译后弹出时长、花费、双方句数和延迟，可以导出对话记录（文本或 CSV），或让 AI 总结这一局（点了才请求，按量计费，很便宜）。
- **赛后复盘**：停止翻译后用更准的离线识别把这一局的录音重听一遍，挑出最可疑的约 10 句请你判对错，反复听错的词一键加进术语；游戏里按 F5 记下“刚才那句不对”。
- **语气跟着你**：激动、生气、慌张地说，队友听到的译音也带上情绪；喊得急时读得急一点（语速和音量，音色不变）；队友连着说、播报排队时自动读快一点。
- **长句边听边看**：队友话还没说完，浮窗就先出译文（淡色部分可能还会变），说完换成正式译文，播报不变。
- **语音包**：自带 38 段常用梗音频，点一下就放给队友听，也可以拖入自己的音频；设一个轮盘键，游戏里按住它滑动鼠标就能发，不用切窗口。
- **区分不同队友（试验）**：在本机按声音特征把队友分成“队友 A / B / C”并用颜色标出，可以改名，也可以让不同队友用不同的音色。声纹只在内存里，不上传。
- **对话记录里直接纠错**：鼠标移到某句话上点“反馈”，标记听错、翻错、不该跳过，或者直接改正这个词以后该怎么翻，下一句就生效。
- **断线自己接上**：耳机、麦克风拔掉再插回，或者断网又恢复，翻译自动继续，不用重新点开始。只等原来那个设备回来，绝不偷偷换成别的设备。
- **防误播**：只是附和的语气词（yeah / okay）、半截话、听不清的碎片不播报；翻译没把握时提示“可能是……”；译文混入别的语言会自动重翻。
- **边说边翻（可选）**：按住说话期间每说完一个分句（停顿约 0.4 秒，或说到逗号）就先发给队友，长话不用等到松键。发出去的撤不回来。
- **按住说原声**：按住鼠标后侧键说话时，原声直接发给队友、不翻译（例如和听得懂你的队友说话、喊名字）。音量自动对齐译音，长句说到后面变轻也会提起来。松开后这段话记成文字卡片，可以回看和重听（识别按量计费，很便宜）。
- **两个音量滑块**：在控制台分别调队友听到的音量（译音和原声一起）和你听到的音量（队友原声和翻译播报一起），拖动立即生效。
- **中文 / English / 日本語 / 한국어 / Русский 界面**：第一次打开跟随系统语言（这五种以外用英文），之后在左下角随时换；安装包也有这五种语言。
- **像真人的声音**：可选 Qwen3-TTS / CosyVoice 多种中、英、日、韩、俄音色，支持用一句话描述“设计”自己的声音。
- **个人音色（试验）**：分 5 段说约 30 秒中文，让队友听到用你自己的声音说的英文、日语、韩语、俄语；有经典版、高保真版（默认，长句更像本人）和母语发音版（英文口音更轻）。
- **游戏内字幕浮窗**：鼠标穿透、不抢焦点；按 F6 拖动、改大小、调透明度和配色，内容自动铺满浮窗。
- **新手友好**：
  - 缺虚拟声卡时一键“安装环境”，自动从 VB-Audio 官网下载、校验签名、安装并配置好设备
  - 点开始前自动检查：声卡和设备选好没有，Key 对不对、有没有欠费、模型开通没有、能不能连上网。识别、翻译、合成各真的试用一次（约一秒，不到一分钱，10 分钟内不重复查），有问题一次列出来并告诉你怎么处理
  - “试音”向导：分三步确认麦克风有声音、译音送得进游戏、队友的声音听得到
  - 花费按平台返回的实际用量计算，能看今天、本月和各环节的明细；单次上限随时可调，到了自动暂停
  - 设置写到一半断电也不会丢：文件坏了自动用备份恢复，并告诉你恢复了什么
  - 关闭窗口可最小化到右下角托盘，翻译和快捷键照常工作
  - 有新版本时软件里提示，一键下载、校验并安装，升级后列出新功能；日志和录音按总大小自动清理
- **安全**：不注入游戏、不 Hook DirectX，快捷键用 Raw Input；发送方向出错时虚拟麦克风只会静音，绝不会改发你的原声；主程序崩溃时守护进程自动恢复队友原声。

| 术语 | 对话记录里反馈 | 本局总结 |
|---|---|---|
| <img src="docs/images/terms.png" width="300"/> | <img src="docs/images/feedback.png" width="300"/> | <img src="docs/images/report.png" width="300"/> |

| 一键安装环境 | 开始前检查 | 字幕浮窗 |
|---|---|---|
| <img src="docs/images/setup-missing.png" width="300"/> | <img src="docs/images/notice.png" width="300"/> | <img src="docs/images/float.png" width="300"/> |

| 试音向导 | 社区术语包 | 花费明细 |
|---|---|---|
| <img src="docs/images/soundcheck.png" width="300"/> | <img src="docs/images/terms-community.png" width="300"/> | <img src="docs/images/budget.png" width="300"/> |

| 声音 | 设置 | English 界面 |
|---|---|---|
| <img src="docs/images/voice.png" width="300"/> | <img src="docs/images/settings.png" width="300"/> | <img src="docs/images/home-en.png" width="300"/> |

| 赛后复盘 | 语音包轮盘 | 我和队友 |
|---|---|---|
| <img src="docs/images/review.png" width="300"/> | <img src="docs/images/wheel.png" width="300"/> | <img src="docs/images/terms-players.png" width="300"/> |

## 工作原理

```
发送：你的麦克风 →（按住说话）→ 识别你的话 → 翻译 → 按队友听的语种合成 → 虚拟声卡 VB-CABLE → 游戏 / 语音软件把 CABLE Output 当麦克风
接收：游戏的“语音聊天输出”= 虚拟声卡 Hi-Fi Cable → 语音检测 → 识别队友的话 → 翻译 → 按你听的语种合成 ┐
                                              └→ 队友原声（压低，可按住放大）───────────────┴→ 你的耳机
游戏音效：直接走游戏自己的输出设备到耳机，不经过本软件。
```

云端服务全部使用 **阿里云百炼（北京）**：`qwen3-asr-flash-realtime`（队友的话，自动判断语种）和 `fun-asr-realtime`（我的话，带游戏热词）实时识别，`qwen-audio-3.1-asr-flash-message` 显示说话过程中的文字，`qwen3.8-flash` 翻译（“自然”档，默认；“均衡”用 `qwen3.7-flash`，“快”用 `qwen-flash`），`qwen3-tts-flash` / `qwen-audio-3.1-tts-flash` 等合成。
实测延迟（2026-11-24 真实对局约 1.5 小时、中译英、英译中两个方向共 275 句）：从软件判定一句说完（发送是松开按键，接收是队友停顿约 0.45 秒）到开始播放译音，**中位数约 1.1 秒，95% 在 1.6 秒以内**。不含停顿判定本身和游戏语音的网络传输。

## 下载与安装

到 [Releases](https://github.com/FlippySun/GameVoiceTranslator/releases/latest) 下载 `GameVoiceTranslator-Setup-x.y.z.exe`，双击安装即可（自带运行环境，不需要另外装 .NET，也不需要管理员权限）。

> 安装包没有数字签名，Windows 可能提示“Windows 已保护你的电脑”，点 **更多信息 → 仍要运行**。

系统要求：Windows 10 / 11（64 位），能联网，一个阿里云百炼账号。

## 三步开始

1. **安装环境**：打开软件 →“设备与接入”→ 点 **安装环境**。软件会从 [VB-Audio 官网](https://vb-audio.com/Cable/)下载两条免费的虚拟声卡（VB-CABLE、Hi-Fi Cable），校验签名后安装（弹一次管理员授权），并自动选好设备。
2. **配置 API Key**：点 **去创建 API Key** 打开[阿里云百炼控制台](https://bailian.console.aliyun.com/cn-beijing/settings/api-key)，创建一个“按量付费”的 Key（`sk-ws-` 开头），粘贴回软件保存。Key 用 Windows 当前用户加密保存在本机。
3. **在游戏 / 语音软件里选设备**，然后回到控制台点开始：

| 软件 | 麦克风 / 输入设备 | 语音输出设备 | 其他 |
|---|---|---|---|
| COD MW4（设置 → 音频） | `CABLE Output (VB-Audio Virtual Cable)` | `Hi-Fi Cable Input (VB-Audio Hi-Fi Cable)` | 游戏音效设备保持耳机；语音录制选“开放麦克风”；显示模式用“无边框全屏” |
| KOOK | `CABLE Output` | `Hi-Fi Cable Input` | 自由麦；关闭降噪、回声消除、自动增益 |
| Discord | `CABLE Output` | `Hi-Fi Cable Input` | 语音激活并关闭“自动确定灵敏度”；关闭噪声抑制、回声消除、衰减 |

> 建议在 Windows 控制面板 → 声音 →“通信”页选“不执行任何操作”，否则 Windows 检测到通话时会把游戏音量压低。

都选好以后，在“设备与接入”点 **试音** 走一遍，进游戏前就能知道哪一步没通。

### 快捷键（可在“浮窗与快捷键”里改）

| 按键 | 作用 |
|---|---|
| 鼠标前侧键（按住） | 说话；松开后这句会完整翻译并发出 |
| 鼠标前侧键（松开后快速双击） | 取消刚说的那句（还没发出去的部分） |
| 鼠标后侧键（按住） | 说原声：麦克风原声直接发给队友，不翻译；还没播完的译音先暂停；松开后这段话记进控制台和历史 |
| F7 | 取消本句（已经播出去的无法撤回） |
| F8 | 停止 / 恢复发送 |
| F9（按住） | 暂停翻译播报，听队友原声 |
| F10 | 在自己耳机里重播上一句翻译 |
| F11 | 停止 / 恢复翻译播报 |
| F5 | 刚才那句不对：记下刚出结果的那一句，停止后在复盘里处理 |
| 语音包轮盘键（默认不设） | 按住弹出轮盘，滑动鼠标选一段、松手发给队友 |
| F6 | 编辑浮窗：拖动、改大小、调样式；再按一次锁定 |

## 费用

费用由阿里云百炼按用量收取，本软件不收费。花多少取决于你和队友说了多少话、选了什么音色：例如用默认设置说一句 7 秒的中文，识别、翻译、合成加起来约 **¥0.007**（2026-12-22 按官方价实测）。

左下角显示今天的花费，点开能看本次、今天、本月和各环节明细，也可以设置单次上限（默认 ¥5，到了自动暂停，队友原声照常）。这些数字是用平台返回的用量乘以官方价目算的，不含免费额度和优惠；实际扣费以阿里云账单为准，点“打开阿里云费用中心”可以查看。

## 常见问题

<details>
<summary>队友说的很多“yeah / okay”没有播报？</summary>

这是有意的：单纯附和的语气词、听不清的单个词和半截话只显示字幕，不播报，避免耳机里一直响。真正的报点（behind、sniper、push……）照常播报。
</details>

<details>
<summary>提示 Key 不对、欠费、没开通，或者免费额度用完了？</summary>

这几种情况不会自己好，软件会直接说明是哪一种、去哪里处理。处理完重新点开始就行。
</details>

<details>
<summary>打游戏时耳机掉线，或者网断了？</summary>

不用管。设备插回来、网络恢复以后，翻译会自动接着工作。软件只认原来那个设备，不会自己改用别的；想换一个设备的话，先停止翻译，到“设备与接入”里重新选。断网期间没翻译出来的话不会补播，这时队友原声会恢复正常音量。
</details>

<details>
<summary>玩的游戏没有自动换成对应的术语包？</summary>

先看“术语”页的“玩哪个游戏就自动换成哪个包”有没有打开；守望先锋、彩虹六号的包要先在“社区术语包”里下载。如果你在这个游戏里手动选过别的包，软件会听你的，直到你换另一个游戏。还是不行的话，可能是游戏的进程名和术语包里写的不一样，欢迎提 Issue 告诉我们任务管理器“详细信息”里显示的名字。
</details>

<details>
<summary>在游戏里按快捷键没反应，切到别的窗口就正常？</summary>

游戏（或它的反作弊）以管理员身份运行时，Windows 不会把游戏里的按键交给普通权限的程序。翻译时软件发现这种情况会提醒你，点“重新打开”或“总是这样”就会以管理员身份运行；也可以在“设置 → 常规”里打开“以管理员身份运行”。
</details>

<details>
<summary>为什么不能用 Token Plan / Coding Plan 的 sk-sp- Key？</summary>

那类 Key 只允许在开发工具里交互使用，也不包含实时语音识别和合成。请创建“按量付费”的 Key（`sk-ws-` 开头）。
</details>

<details>
<summary>安装虚拟声卡后，电脑的声音跑到虚拟声卡里了？</summary>

“安装环境”会在安装后自动把 Windows 默认设备恢复成安装前的样子。如果你是手动安装的，请在 Windows 声音设置里把默认播放设备改回耳机。
</details>

<details>
<summary>会被反作弊检测吗？</summary>

本软件不注入游戏进程、不读写游戏内存、不 Hook 图形接口；快捷键用系统 Raw Input 读取，浮窗是普通的置顶透明窗口；自动切换术语包只看当前窗口属于哪个程序（程序名）。它在游戏看来只是一个麦克风设备。注意：COD 有 AI 语音审核，你的英文译音会以你的账号身份被审核。
</details>

<details>
<summary>我的语音和 Key 会上传到哪里？</summary>

语音只发送到阿里云百炼做识别、翻译和合成。API Key 用 Windows DPAPI 加密保存在 `%APPDATA%\GameVoiceTranslator`。“保存识别音频”默认关闭，打开后录音也只保存在本机日志目录。

“区分不同队友”的声纹在本机计算、只在内存里，不上传也不保存。你在对话记录里提交的反馈（含那句的录音）保存在 `%APPDATA%\GameVoiceTranslator\feedback`，只有你自己点“导出反馈包”时才会打包，不会自动上传。检查更新只访问 GitHub。
</details>

## 已知问题

- **声音设计不支持日语、韩语和俄语**：按阿里云官方文档，用一句话“设计”声音时，声音描述只支持中文或英文，暂时不支持日语、韩语和俄语。
- **情绪只能按内容和音量判断**：声音复刻模型不能照着你的原声模仿语气；译音的情绪是按你说的话和喊得急不急选的，只靠语气表达的讽刺或低落听不出来。Qwen3 和旧版 CosyVoice 音色不带情绪。

## 参与开发

需要 Windows 10/11、[.NET 10 SDK](https://dotnet.microsoft.com/download) 和 [Node.js](https://nodejs.org/) 22 或更新（主窗口界面在 `src/GVT.Web`，`dotnet build` 会自动构建它）。

```powershell
git clone https://github.com/FlippySun/GameVoiceTranslator.git
cd GameVoiceTranslator
dotnet build
dotnet test                                   # 单元测试（不需要网络和声卡）
dotnet run --project src/GVT.App              # 运行
powershell -File installer\build-installer.ps1  # 生成安装包（需要 Inno Setup 6）
```

```
src/GVT.Core      核心：音频采集/混音/有序播放队列/VAD、阿里云客户端、双通道调度与取消、环境检查、术语包、反馈、声纹聚类、自动更新
src/GVT.Core/Terms/Packs  内置游戏术语包
community/packs   社区术语包（软件里直接浏览下载，欢迎贡献其他游戏）
src/GVT.App       WPF 界面、游戏内字幕浮窗、托盘、Raw Input 快捷键、一键安装环境
src/GVT.Watchdog  崩溃守护：主程序意外退出时恢复队友原声
src/GVT.Replay    离线测试工具：翻译语料回归、识别方案对比、完整链路延迟、真实录音回放
tests/GVT.Tests   单元测试
corpus/           中英关键语义测试语料
installer/        Inno Setup 安装包脚本
```

`GVT.Replay` 常用命令：`regress`（翻译回归测试：跑 `corpus/` 全部固定语料，和 `corpus/baseline.json` 比较误译率和延迟，也可以用 `tools/regress.ps1`）、`mt corpus/zh2en.tsv`（单份语料翻译）、`run <录音目录> --dir en2zh`（真实录音整链回放）、`asr-ab <录音目录>`（识别方案对比）、`spk-eval <声纹模型> --utt <录音目录>`（区分队友评估）、`env-check`（检查 Key 有没有存、声卡和设备）、`service-check`（识别、翻译、合成各真的试用一次）、`pack-index`（重新生成社区术语包索引）。

### 贡献术语包

术语包是一个 JSON 文件，格式见 [`src/GVT.Core/Terms/Packs/cod.json`](src/GVT.Core/Terms/Packs/cod.json)：`GameZh` / `GameEn` 是识别和翻译用的游戏名，`Extends: "fps"` 表示在“通用射击游戏”的基础上叠加；每个词条有中英文说法、别名、常被听成的错写法（`Misheard`）、分类，枪名之类的专名设 `KeepOriginal: true`；`Processes` 写上游戏的进程名，玩家打开这个游戏时就会自动换成你的包。

先在软件的“术语”页里整理好再“导出…”，把文件放进 [`community/packs/`](community/packs/README.md)，运行 `dotnet run --project src/GVT.Replay -- pack-index` 更新索引，然后提 PR。合并后所有玩家都能在“社区术语包”里下载，不用等新版本。

软件内“反馈”的内容停止翻译时会自动整理成回归语料（`%APPDATA%\GameVoiceTranslator\feedback\corpus`），格式和 `corpus/*.tsv` 一样，可以直接用 `GVT.Replay mt` 跑。

欢迎提 Issue 和 PR，详见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 许可

本项目以 [GPL-3.0](LICENSE) 协议开源。第三方组件见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

虚拟声卡 VB-CABLE、Hi-Fi Cable 是 [VB-Audio](https://vb-audio.com) 的捐赠软件，**不包含在本项目和安装包中**，由软件在你点击“安装环境”时从 VB-Audio 官网下载。如果它们对你有用，欢迎向 VB-Audio 捐赠支持。

“语音包”自带的音频来自网络（多数来自爱给网），版权归原作者；如有侵权请提 Issue，会在下个版本删除。

本项目与 Activision、暴雪、育碧等游戏厂商及阿里云均无关联，游戏名称和商标归各自所有者。

---

## English

**GameVoiceTranslator** is a Windows app for real-time, two-way voice translation in multiplayer games. It works between Chinese, English, Japanese, Korean and Russian in any direction: you pick what you speak, what your teammates hear, what they speak and what you hear. For example, you speak Chinese and your teammates hear natural English in game voice chat; they speak Japanese and you hear Chinese in your headphones, while game audio stays untouched. When both sides of a direction use the same language, nothing is translated: your own voice goes out, and their lines only show up as text. It routes audio through two virtual audio cables (VB-Audio VB-CABLE and Hi-Fi Cable, downloaded from the official site on demand), and uses Alibaba Cloud Model Studio (DashScope) for streaming ASR, LLM translation and TTS. It ships game terminology packs (Call of Duty, Delta Force, CS2, VALORANT, Apex Legends, PUBG and Marvel Rivals built in; community packs such as Overwatch and Rainbow Six Siege can be downloaded in the app) and switches to the right pack when you launch a game. It answers short callouts instantly from a lookup table and translates while a teammate pauses to cut latency, shows a draft translation of long sentences while a teammate is still talking, can send your own long sentences in parts while you still hold push-to-talk (off by default; what has been sent cannot be taken back), lets your translated voice sound excited, angry or panicked when you do (qwen-audio voices), includes a soundboard with a hold-to-open mouse wheel, chimes when a teammate calls your name or asks you something, speaks your translation a bit faster and louder when you shout, shows a session summary when you stop (stats, transcript export, an optional AI recap) and lets you review it with a more accurate offline recognizer, can speak the translation in your own voice (experimental), can tell teammates apart with an on-device speaker-embedding model, phrases translations the way native gamers actually talk (Fast / Balanced / Natural styles), lets you cancel a misheard sentence by double-clicking push-to-talk before it is sent, lets you correct any line right in the conversation view, and updates itself from GitHub Releases.

Before you start, it makes one tiny real request to each service, so a wrong key, an overdue account or a network problem shows up right away, and a three-step sound check confirms that your mic, the translated voice and your teammates' audio all get through. If a headset is unplugged or the network drops, translation picks up again once it is back, without ever switching to a different device. Spending is calculated from the usage the platform reports, with totals for today and this month and an adjustable per-session limit.

Built with C# / .NET 10 / WPF, licensed under GPL-3.0. The interface and installer are available in Simplified Chinese, English, Japanese, Korean and Russian (switch in the bottom-left corner; the first launch follows your Windows language and falls back to English).

**Known issues**

- Voice design (describing a voice in one sentence) only accepts descriptions in Chinese or English, as documented by Alibaba Cloud; Japanese, Korean and Russian are not supported.
- Emotion is picked from what you say and how loudly and fast you say it; the voice cannot copy your tone from the audio, so sarcasm or sadness expressed only by tone is missed. Qwen3 and legacy CosyVoice voices carry no emotion.
