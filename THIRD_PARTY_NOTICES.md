# 第三方组件说明 / Third-Party Notices

本项目使用或引用了以下第三方组件，各自遵循其原始许可证。

| 组件 | 用途 | 许可证 | 来源 |
|---|---|---|---|
| NAudio 2.2.1 | WASAPI 音频采集与播放 | MIT | https://github.com/naudio/NAudio |
| Microsoft.ML.OnnxRuntime | 运行 Silero VAD 和声纹模型 | MIT | https://github.com/microsoft/onnxruntime |
| Silero VAD（`models/silero_vad.onnx`） | 语音活动检测 | MIT | https://github.com/snakers4/silero-vad |
| 3D-Speaker CAM++ 中英文声纹模型（`models/speaker_campplus_zh_en.onnx`，即 `iic/speech_campplus_sv_zh_en_16k-common_advanced`，由 sherpa-onnx 导出为 ONNX） | 区分不同队友（本机声纹聚类） | Apache-2.0 | https://www.modelscope.cn/models/iic/speech_campplus_sv_zh_en_16k-common_advanced ，导出版本：https://github.com/k2-fsa/sherpa-onnx/releases/tag/speaker-recongition-models |
| System.Security.Cryptography.ProtectedData | DPAPI 加密保存 API Key | MIT | https://github.com/dotnet/runtime |
| CommunityToolkit.Mvvm | 界面的数据绑定和命令（MVVM） | MIT | https://github.com/CommunityToolkit/dotnet |
| 自带语音包（`assets/soundboard/`，38 段音频） | “语音包”页的默认音频 | 来自网络（多数来自爱给网 aigei.com），版权归原作者 | 如有侵权请提 Issue，会在下个版本删除 |
| .NET 运行时（安装包内置） | 运行环境 | MIT | https://github.com/dotnet/runtime |
| Inno Setup | 制作安装包（仅构建时使用） | Inno Setup License | https://jrsoftware.org/isinfo.php |
| Inno Setup 简体中文语言文件（`installer/ChineseSimplified.isl`） | 安装界面中文 | 随 Inno Setup 分发 | https://github.com/jrsoftware/issrc |
| Microsoft Edge WebView2 SDK | 在主窗口里显示网页界面（运行时由 Windows 提供，不打包） | BSD-3-Clause，Copyright (c) Microsoft Corporation | https://www.nuget.org/packages/Microsoft.Web.WebView2 |
| React、React DOM | 主窗口界面 | MIT，Copyright (c) Meta Platforms | https://github.com/facebook/react |
| Radix Primitives | 弹窗、下拉、开关、滑块等基础交互 | MIT，Copyright (c) WorkOS | https://github.com/radix-ui/primitives |
| Motion | 页面和弹层动效 | MIT | https://github.com/motiondivision/motion |
| anime.js | logo 变形和启动动画 | MIT，Copyright (c) Julian Garnier | https://github.com/juliangarnier/anime |
| Magic UI | 背景光、边框流光的做法参考（用纯 CSS 重新实现） | MIT | https://github.com/magicuidesign/magicui |
| cmdk | 命令面板（Ctrl+K） | MIT，Copyright (c) Paco Coursey | https://github.com/pacocoursey/cmdk |
| Apache ECharts（含 ZRender） | 数据页图表 | Apache-2.0，Copyright 2017-2026 The Apache Software Foundation（ZRender 为 BSD-3-Clause） | https://github.com/apache/echarts |
| react-dropzone | 语音包拖入文件 | MIT | https://github.com/react-dropzone/react-dropzone |
| react-toggle-dark-mode（及其依赖 @swc/helpers） | 深浅色切换按钮 | MIT（@swc/helpers 为 Apache-2.0） | https://github.com/JoseRFelix/react-toggle-dark-mode |
| Lucide | 界面图标 | ISC | https://github.com/lucide-icons/lucide |
| ToolGood.Words.Pinyin 3.1.0.4 | 汉字转拼音（翻译时认出被识别成同音字的游戏词） | MIT，Copyright (c) 2020 ToolGood | https://github.com/toolgood/ToolGood.Words.Pinyin |

## 不随本项目分发的软件

- **VB-CABLE Virtual Audio Device、Hi-Fi Cable & ASIO Bridge**（© Vincent Burel / VB-Audio Software）：捐赠软件，不包含在本仓库和安装包中。
  软件里的“安装环境”按钮会在用户点击时，从 VB-Audio 官网（`download.vb-audio.com`）下载官方安装包，
  校验 Authenticode 签名（必须有效且由 VB-Audio 作者签名）后再安装。授权说明见 https://vb-audio.com/Services/licensing.htm 。
- **阿里云百炼（DashScope）**：云端识别、翻译、合成服务，需要用户自己的账号和 API Key，按阿里云的服务条款与价格计费。

## 商标

Call of Duty、Modern Warfare 是 Activision Publishing, Inc. 的商标；KOOK、Discord 及阿里云等名称归各自所有者。本项目与上述公司均无关联，提及它们仅为说明兼容的使用场景。
