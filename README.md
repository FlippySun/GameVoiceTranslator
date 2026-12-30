<div align="center">

<img src="src/GVT.App/Assets/app.png" width="88" alt="游戏双译图标"/>

# 游戏双译 · GameVoiceTranslator

### 打游戏时的实时双向语音翻译

**你说中文，队友听到英文；队友说日语，你听到中文。游戏音效照常。**<br/>
中 · 英 · 日 · 韩 · 俄，任意方向

<a href="https://github.com/FlippySun/GameVoiceTranslator/releases/latest"><img src="https://img.shields.io/badge/%E4%B8%8B%E8%BD%BD%E6%9C%80%E6%96%B0%E7%89%88-Windows%2010%20%2F%2011-22c7e0?style=for-the-badge&logo=windows&logoColor=white" alt="下载最新版"/></a>

[![Release](https://img.shields.io/github/v/release/FlippySun/GameVoiceTranslator?style=flat-square&label=%E7%89%88%E6%9C%AC)](https://github.com/FlippySun/GameVoiceTranslator/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/FlippySun/GameVoiceTranslator/total?style=flat-square&label=%E4%B8%8B%E8%BD%BD%E9%87%8F&color=ff9f43)](https://github.com/FlippySun/GameVoiceTranslator/releases)
[![CI](https://img.shields.io/github/actions/workflow/status/FlippySun/GameVoiceTranslator/ci.yml?style=flat-square&label=CI)](https://github.com/FlippySun/GameVoiceTranslator/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/License-GPLv3-blue?style=flat-square)](LICENSE)

[快速开始](#三步开始) · [功能](docs/FEATURES.md) · [常见问题](#常见问题) · [更新日志](CHANGELOG.md) · [English](#english)

<br/>

<img src="docs/images/hero.webp" width="880" alt="打开软件后，我和队友的话实时翻译出现在控制台里"/>

<sub>软件实机画面，对话内容为演示数据</sub>

</div>

<br/>

<table>
<tr>
<td width="33%" align="center"><h3>⚡ 约 1.1 秒</h3>说完一句到开始播放译音<br/><sub>真实对局实测中位数</sub></td>
<td width="33%" align="center"><h3>💰 约 ¥0.007 / 句</h3>7 秒的话，阿里云按量计费<br/><sub>本软件免费开源</sub></td>
<td width="33%" align="center"><h3>🛡️ 不碰游戏</h3>不注入、不读内存、不 Hook<br/><sub>对游戏来说只是一个麦克风</sub></td>
</tr>
</table>

## 能帮你什么

<table>
<tr>
<td width="33%" valign="top">

**🎧 听懂队友**

- 自动判断语种，中英混着说也行
- 长句没说完，字幕先出来
- 短报点直接查表，不等大模型
- 叫你名字、问你话时先响一声

</td>
<td width="33%" valign="top">

**🎙️ 说给队友**

- 按住侧键说话，松开就发
- 译得像母语玩家，不是机翻
- 说错了双击撤回
- 激动、着急时译音带上情绪

</td>
<td width="33%" valign="top">

**🎮 懂游戏**

- 7 个游戏的术语包，开游戏自动切换
- 翻错了在对话里直接改，下一句生效
- 赛后复盘，反复听错的词一键记住
- 语音包轮盘，游戏里一甩就发

</td>
</tr>
</table>

## 游戏里只看到这些

<div align="center">
<img src="docs/images/ingame.webp" width="880" alt="字幕浮窗和语音包轮盘"/>
<br/><sub>字幕浮窗（鼠标穿透、不抢焦点）和语音包轮盘（按住按键、滑动鼠标、松手发给队友）</sub>
</div>

## 好看，也好用

<div align="center">

<img src="docs/images/tour.webp" width="880" alt="术语、数据、命令面板、三套风格切换"/>

<sub>术语 · 花费和延迟数据 · <kbd>Ctrl</kbd>+<kbd>K</kbd> 搜任何功能 · 随手换风格</sub>

<br/><br/>

<img src="docs/images/themes.webp" width="880" alt="玻璃、流光、极简三套风格的深色和浅色"/>

<sub>玻璃 · 流光 · 极简，各有深色和浅色</sub>

</div>

<br/>

| 游戏术语包 | 赛后复盘 |
|:---:|:---:|
| <img src="docs/images/terms.webp" width="430" alt="术语页"/> | <img src="docs/images/review.webp" width="430" alt="赛后复盘"/> |
| **本局总结** | **缺声卡一键安装** |
| <img src="docs/images/report.webp" width="430" alt="本局总结"/> | <img src="docs/images/setup.webp" width="430" alt="设备与接入页"/> |

还有个人音色、区分不同队友、按住说原声、断线自动接上、开始前自动检查……见 **[完整功能列表](docs/FEATURES.md)**。

## 三步开始

**① 下载安装**　到 [Releases](https://github.com/FlippySun/GameVoiceTranslator/releases/latest) 下载 `GameVoiceTranslator-Setup-x.y.z.exe`，双击即可，不用装 .NET，也不用管理员权限。
安装包没有数字签名，Windows 提示“已保护你的电脑”时点 **更多信息 → 仍要运行**。

**② 装声卡、填 Key**　打开软件的“设备与接入”页：

- 点 **安装环境**：从 [VB-Audio 官网](https://vb-audio.com/Cable/)下载两条免费虚拟声卡，校验签名后装好并自动选好设备
- 点 **去创建 API Key**：在[阿里云百炼](https://bailian.console.aliyun.com/cn-beijing/settings/api-key)建一个“按量付费”的 Key（`sk-ws-` 开头），粘回来保存

**③ 在游戏里选设备，回到控制台点开始**

| 软件 | 麦克风 | 语音输出 | 其他 |
|---|---|---|---|
| COD MW4 | `CABLE Output` | `Hi-Fi Cable Input` | 音效设备保持耳机；开放麦克风；无边框全屏 |
| KOOK | `CABLE Output` | `Hi-Fi Cable Input` | 自由麦；关闭降噪、回声消除、自动增益 |
| Discord | `CABLE Output` | `Hi-Fi Cable Input` | 语音激活、关闭自动灵敏度、噪声抑制、回声消除和衰减 |

进游戏前可以点 **试音**，三步确认麦克风、译音、队友声音都通。
建议在 Windows 声音设置的“通信”页选“不执行任何操作”，避免游戏音量被压低。

> **系统要求**：Windows 10 / 11（64 位）、能联网、一个阿里云百炼账号。主窗口用到系统的 Microsoft Edge WebView2 运行时（Windows 11 自带，多数 Windows 10 也有；没有时软件会给下载地址）。

<details>
<summary><b>快捷键</b>（都能在“浮窗与快捷键”里改）</summary>

| 按键 | 作用 |
|---|---|
| 鼠标前侧键（按住） | 说话，松开后翻译并发出 |
| 鼠标前侧键（松开后快速双击） | 取消刚说的那句（还没发出去的部分） |
| 鼠标后侧键（按住） | 原声直接发给队友，不翻译 |
| F7 | 取消本句 |
| F8 | 停止 / 恢复发送 |
| F9（按住） | 暂停翻译播报，听队友原声 |
| F10 | 重播上一句翻译（只有自己听到） |
| F11 | 停止 / 恢复翻译播报 |
| F5 | 标记“刚才那句不对”，赛后复盘处理 |
| F6 | 编辑浮窗：拖动、改大小、调样式 |
| 轮盘键（默认不设） | 按住弹出语音包轮盘 |

</details>

<details>
<summary><b>费用</b></summary>

费用由阿里云百炼按用量收取，本软件不收费。用默认设置说一句 7 秒的中文，识别、翻译、合成合计约 ¥0.007（2026-12-22 按官方价实测）。

左上角显示今天的花费，“数据”页有每天的明细；单次上限默认 ¥5，到了自动暂停，队友原声照常。软件里的数字按平台返回的用量乘官方价目计算，不含免费额度和优惠，实际扣费以阿里云账单为准。

</details>

## 常见问题

<details>
<summary>会被反作弊检测吗？</summary>

本软件不注入游戏进程、不读写游戏内存、不 Hook 图形接口；快捷键用系统 Raw Input 读取，浮窗是普通的置顶透明窗口；自动切换术语包只看当前窗口属于哪个程序。它在游戏看来只是一个麦克风设备。注意：COD 有 AI 语音审核，你的译音会以你的账号身份被审核。
</details>

<details>
<summary>我的语音和 Key 会上传到哪里？</summary>

语音只发送到阿里云百炼做识别、翻译和合成。API Key 用 Windows DPAPI 加密保存在本机 `%APPDATA%\GameVoiceTranslator`。“保存识别音频”默认关闭，打开后录音也只保存在本机。区分队友用的声纹只在内存里；对话里提交的反馈存在本机，只有你点“导出反馈包”才打包。检查更新只访问 GitHub。
</details>

<details>
<summary>队友说的很多“yeah / okay”没有播报？</summary>

这是有意的：附和的语气词、听不清的单个词和半截话只显示字幕。真正的报点（behind、sniper、push……）照常播报。
</details>

<details>
<summary>在游戏里按快捷键没反应，切到别的窗口就正常？</summary>

游戏（或反作弊）以管理员身份运行时，Windows 不会把按键交给普通权限的程序。软件发现这种情况会提醒你，点“重新打开”即可；也可以在“设置”页打开“以管理员身份运行”。
</details>

<details>
<summary>提示 Key 不对、欠费、没开通，或者免费额度用完了？</summary>

软件会直接说明是哪一种、去哪里处理。处理完重新点开始就行。
</details>

<details>
<summary>打游戏时耳机掉线，或者网断了？</summary>

不用管。设备插回来、网络恢复后翻译自动接着工作，且只认原来那个设备。想换设备的话，先停止翻译，到“设备与接入”里重新选。
</details>

<details>
<summary>玩的游戏没有自动换术语包？</summary>

看一下“术语”页的“玩哪个游戏就自动换成哪个包”是否打开；守望先锋、彩虹六号的包要先在“社区术语包”里下载。如果你在这个游戏里手动选过别的包，软件会听你的。仍不行的话，欢迎提 Issue 告诉我们任务管理器“详细信息”里的进程名。
</details>

<details>
<summary>为什么不能用 Token Plan / Coding Plan 的 sk-sp- Key？</summary>

那类 Key 只允许在开发工具里交互使用，也不包含实时语音识别和合成。请创建“按量付费”的 Key（`sk-ws-` 开头）。
</details>

<details>
<summary>装了虚拟声卡后，电脑的声音跑到虚拟声卡里了？</summary>

“安装环境”装完会自动恢复原来的默认设备。如果你是手动安装的，请在 Windows 声音设置里把默认播放设备改回耳机。
</details>

**已知问题**：声音设计的描述只支持中文或英文（阿里云限制）；译音的情绪按内容和音量判断，不能模仿你的语气，Qwen3 和旧版 CosyVoice 音色不带情绪。

## 参与开发

需要 Windows 10/11、[.NET 10 SDK](https://dotnet.microsoft.com/download) 和 [Node.js](https://nodejs.org/) 22 或更新。

```powershell
git clone https://github.com/FlippySun/GameVoiceTranslator.git
cd GameVoiceTranslator
dotnet build                      # 会一起构建 src/GVT.Web 里的界面
dotnet test                       # 不需要网络和声卡
dotnet run --project src/GVT.App
```

项目结构、测试工具和术语包贡献方法见 [CONTRIBUTING.md](CONTRIBUTING.md)；给别的游戏做术语包见 [community/packs](community/packs/README.md)。欢迎提 Issue 和 PR。

## 许可

本项目以 [GPL-3.0](LICENSE) 协议开源，第三方组件见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

虚拟声卡 VB-CABLE、Hi-Fi Cable 是 [VB-Audio](https://vb-audio.com) 的捐赠软件，**不包含在本项目和安装包中**，欢迎向 VB-Audio 捐赠。“语音包”自带的音频来自网络（多数来自爱给网），版权归原作者，如有侵权请提 Issue。本项目与 Activision、暴雪、育碧等游戏厂商及阿里云均无关联，游戏名称和商标归各自所有者。

---

## English

**Real-time, two-way voice translation for multiplayer games on Windows.** You speak Chinese, your teammates hear English; they speak Japanese, you hear Chinese. Game audio stays untouched. Chinese, English, Japanese, Korean and Russian work in any direction.

- **Fast and cheap** — about 1.1 s median from end of sentence to translated speech; about ¥0.007 per 7-second sentence (pay-as-you-go on Alibaba Cloud Model Studio). The app itself is free.
- **Built for games** — terminology packs for Call of Duty, Delta Force, CS2, VALORANT, Apex Legends, PUBG and Marvel Rivals (more downloadable), instant callouts, subtitle overlay, soundboard wheel, post-match review.
- **Safe** — no injection, no memory reading, no hooks. To the game it is just a microphone (two free VB-Audio virtual cables, installed from the app).
- **Get started** — download from [Releases](https://github.com/FlippySun/GameVoiceTranslator/releases/latest), install the audio cables from the app, paste your Model Studio API key, select the cables in your game or voice app.

Requires Windows 10/11 (64-bit) and the Microsoft Edge WebView2 runtime (included with Windows 11). The interface and installer are available in all five languages. Built with C# / .NET 10, licensed under GPL-3.0.
