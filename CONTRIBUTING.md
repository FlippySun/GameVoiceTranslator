# 参与贡献

感谢你愿意改进游戏双译！

## 提 Issue
- **Bug**：请写清楚系统版本、软件版本、复现步骤，并附上 `%APPDATA%\GameVoiceTranslator\logs` 里对应时间的 `app-*.log`（发之前检查一下，里面不会有 API Key，但可能有你说过的话）。
- **翻译 / 识别不准**：最好给出原话、识别结果和译文（诊断页或 `latency-*.csv` 里都有）。

## 提 PR
1. Fork 后从 `main` 新建分支。
2. 需要 Windows 10/11 + .NET 10 SDK + Node.js 22 或更新。提交前请确认：
   ```powershell
   dotnet build
   dotnet test
   ```
3. 改动翻译提示词、术语表或过滤规则时，请跑一下语料回归，并在 PR 里贴出前后对比（需要自己的 API Key）：
   ```powershell
   dotnet run --project src/GVT.Replay -- mt corpus/zh2en.tsv
   dotnet run --project src/GVT.Replay -- mt corpus/en2zh.tsv --dir en2zh
   ```
4. 界面改动请附截图（`GameVoiceTranslator.exe --shot <目录> --demo` 可以只渲染本软件的界面，不会截到桌面）。

## 项目结构
```
src/GVT.Core      核心：音频采集/混音/有序播放队列/VAD、阿里云客户端、双通道调度与取消、环境检查、术语包、反馈、声纹聚类、自动更新
src/GVT.Core/Terms/Packs  内置游戏术语包
src/GVT.App       WPF 窗口、游戏内字幕浮窗、托盘、Raw Input 快捷键、一键安装环境
src/GVT.Web       主窗口界面（React + Vite，dotnet build 时自动构建）
src/GVT.Watchdog  崩溃守护：主程序意外退出时恢复队友原声
src/GVT.Replay    离线测试工具：翻译语料回归、识别方案对比、完整链路延迟、真实录音回放
tests/GVT.Tests   单元测试
community/packs   社区术语包（软件里直接浏览下载）
corpus/           关键语义测试语料
installer/        Inno Setup 安装包脚本（installer\build-installer.ps1，需要 Inno Setup 6）
```

## 测试工具 GVT.Replay
`regress`（翻译回归测试：跑 `corpus/` 全部固定语料，和 `corpus/baseline.json` 比较误译率和延迟，也可以用 `tools/regress.ps1`）、`mt corpus/zh2en.tsv`（单份语料翻译）、`run <录音目录> --dir en2zh`（真实录音整链回放）、`asr-ab <录音目录>`（识别方案对比）、`spk-eval <声纹模型> --utt <录音目录>`（区分队友评估）、`env-check`（检查 Key 有没有存、声卡和设备）、`service-check`（识别、翻译、合成各试用一次）、`pack-index`（重新生成社区术语包索引）。

## 贡献术语包
术语包是一个 JSON 文件，格式见 [`cod.json`](src/GVT.Core/Terms/Packs/cod.json)：`GameZh` / `GameEn` 是识别和翻译用的游戏名，`Extends: "fps"` 表示在“通用射击游戏”的基础上叠加；每个词条有中英文说法、别名、常被听成的错写法（`Misheard`）、分类，枪名之类的专名设 `KeepOriginal: true`；`Processes` 写上游戏的进程名，玩家打开这个游戏时就会自动换成你的包。

先在软件的“术语”页里整理好再“导出…”，把文件放进 [`community/packs/`](community/packs/README.md)，运行 `dotnet run --project src/GVT.Replay -- pack-index` 更新索引，然后提 PR。合并后所有玩家都能在“社区术语包”里下载，不用等新版本。

软件内“反馈”的内容停止翻译时会自动整理成回归语料（`%APPDATA%\GameVoiceTranslator\feedback\corpus`），格式和 `corpus/*.tsv` 一样，可以直接用 `GVT.Replay mt` 跑。

## 约定
- 代码注释和界面文字用中文；面向用户的文字尽量口语、说清楚“发生了什么、该怎么做”。
- 不要提交任何 API Key、录音或日志；不要把 VB-Audio 的安装包加进仓库（它不允许再分发）。
- 提交即表示你同意以 GPL-3.0 协议授权你的贡献。
