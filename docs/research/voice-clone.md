# 调研：用自己的声音说英文（声音复刻）

> 日期：2026-12-04 · 对应计划：`docs/plans/v1.0.3.md` 功能 6（只做调研）
>
> 说明：本报告所有外部信息都来自 2026-12-04 访问的官方文档或公开资料，见文末“参考资料”。按要求**没有调用任何付费接口**，所以“中文样本复刻后说英文的效果”和“复刻音色的首包延迟”都还没有实测。凡是没查到官方说法的地方，都标了“未核实”或“需实测”。

---

## 1. 结论摘要

**建议做，第一选择是百炼现有的 `qwen-audio-3.1-tts-flash` 声音复刻。先花半天、不到 1 元做一次实测，通过后用 2–3 天接入，放在 1.0.4。**

1. **百炼已经能做，而且几乎是现成的。**
   - 当前默认合成模型 `qwen-audio-3.1-tts-flash` 官方支持“音色复刻”。复刻用的是我们已经在用的 `voice-enrollment` 接口：免费创建，录 10–20 秒，复刻好的音色绑定到这个模型。
   - 合成仍然走现在的 WebSocket 流式通路（`CosyVoiceSession`），按同一个模型计费，**每局成本基本不变**（几分钱）。
   - 代码里 `VoiceCustomization.CloneAsync` 已经写好，只是界面上没有入口。
2. **跨语种（中文样本 → 英文）是最大的未知数，不是能不能用的问题，而是口音。**
   - 百炼文档没有明说复刻音色能说其他语种，但也没有禁止。复刻时的 `language_hints` 用来标明**样本**的语种，合成时的 `language_hints` 用来指定**输出**语种，说明这两件事是分开设计的。
   - Qwen3-TTS 技术报告里，跨语种 zh→en 的错误率为 2.77%，比 CosyVoice3 的 2.98% 低。这说明能读准，但这是开源模型，不是线上的 3.1 版。
   - ElevenLabs 和 MiniMax 的官方文档都写明：**复刻音色会保留样本的原口音**。可以预期所有厂商用中文样本复刻出来的英文都会带中式口音，只是轻重不同。“像我本人”和“英文地道”本来就有冲突，产品上要讲清楚，并提供“用英文样本复刻”的选项。
3. **其他云服务都不比百炼更适合这个项目。**
   - ElevenLabs 质量和延迟都很好，但服务器在海外，从国内访问的延迟和稳定性没法保证，还需要境外信用卡，而且官方说复刻音色会保留原口音。
   - Azure 个人声音需要企业申请、按用途审批，Azure 中国（世纪互联）不提供这个功能，个人开发的桌面软件实际上用不了。
   - 火山引擎“豆包声音复刻”在官方文档里**明确宣传跨语种**，是最强的备选。但每个音色 138 元、每万字符 3 元，还要另外开账号、接一套新协议，也不符合 1.0.3 计划里“合成只用百炼”的约定。只有百炼实测不过关时才考虑。
   - MiniMax 可以直接在百炼里用（同一个 Key），每个音色 9.9 元，但官方 FAQ 说 `language_boost` 不影响复刻口音，而且百炼里只有 HTTP 接口。
4. **建议的验收标准**：复刻音色的首包延迟中位数比系统音色多不超过 100 ms；英文回识别（用 `qwen3-asr-flash` 把合成的英文再识别一遍）的 WER 比系统音色高不超过 5 个百分点；作者和 2–3 名英语母语队友主观认为“听得懂、不别扭”。

---

## 2. 需求与约束

| 项目 | 要求 |
|---|---|
| 输入 | 用户的**中文**语音样本（用户不一定会说英文） |
| 输出 | 听起来像用户本人的**自然英文**，送进虚拟声卡给游戏语音 |
| 延迟 | 现在从说完到出声的中位数约 1.0 s，其中合成首包约 300–400 ms。复刻音色不应明显变慢 |
| 流式 | 需要流式输出音频。最好支持“先建连，拿到译文再发文本”（`CosyVoiceSession.Prepare` 的现有做法） |
| 网络 | 国内直连可用，不依赖代理 |
| 账号 | 最好继续用百炼北京的同一个 API Key（README 和计划都约定“只用阿里云百炼”） |
| 成本 | 现在每局（约 2 小时）¥1–5，主要花在识别上；复刻不应明显增加 |
| 合规 | 只复刻用户本人的声音，取得明确同意，样本用完即删或只存本机 |

**现有代码的情况**（与本调研直接相关）：
- `src/GVT.Core/Config/AppConfig.cs`：`DashScope.TtsModel` 默认是 `qwen-audio-3.1-tts-flash`。
- `src/GVT.Core/Aliyun/Services.cs` 的 `PrepareTts`：`qwen3-tts*` 走 `Qwen3TtsSession`（HTTP + SSE），**其他模型（包括 qwen-audio 和 cosyvoice）都走 `CosyVoiceSession`（WebSocket 双工）**。
- `src/GVT.Core/Aliyun/VoiceCustomization.cs`：
  - 已经有 `DesignAsync`（音色设计，界面已接入）、`CloneAsync`（声音复刻，**界面没有接入**）和 `DeleteAsync`。
  - `CloneAsync` 已经在用推荐的 `audio` 字段，以 Base64 Data URI 方式上传。
  - 还缺：`language_hints`、`enable_preprocess`、`max_prompt_audio_length` 这几个参数，以及 `query_voice` 状态轮询。
- `src/GVT.Core/Config/VoiceCatalog.cs`：`Custom` 列表已经能把账号里的自定义音色放进英文音色列表。`Resolve` 对 qwen-audio 模型不传 `language_hints`。

---

## 3. 百炼现有能力

### 3.1 总表

| 选项 | 复刻接口 / 价格 | 样本要求 | 中文样本 → 英文 | 流式与延迟 | 合成价格（北京） | 配额与有效期 | 北京可用 | 接入工作量 |
|---|---|---|---|---|---|---|---|---|
| **A. `qwen-audio-3.1-tts-flash`（推荐）** | `voice-enrollment`，`target_model=qwen-audio-3.1-tts-flash`；**创建免费** | WAV(16bit)/MP3/M4A；推荐 10–20 s，最长 60 s；≤10 MB；≥16 kHz；至少 5 s 连续朗读，停顿 ≤2 s | 官方**没有明说**；样本支持 16 种语种，合成可以用 `language_hints` 指定语种；第三方文章称“录一遍中文音色，能直接生成英文”，**需实测** | WebSocket 双工流式，和现在的系统音色是同一通路；官方没有给首包毫秒数；复刻音色也支持 `instruction`，现有的“开黑口语”等风格可以继续用 | 按 Token 计费：输入 1.5 元/百万，输出 12 元/百万（音频 Token 的换算见第 6 节） | 每个账号最多 1000 个自定义音色（复刻和设计共用）；官方写“默认长期有效”；RPM 180 | ✅ | **小**：代码基本都在，主要是加录音和同意流程的界面 |
| B. `cosyvoice-v3.5-flash` | 同一个 `voice-enrollment`，`target_model=cosyvoice-v3.5-flash`；免费 | 同上 | 样本支持 11 种语种；官方只说“支持跨多语种合成”，没说复刻音色能否换语种，**需实测** | WebSocket 双工；官方称“大幅减少首包延迟”，没有给数字；复刻音色支持指令 | 0.8 元/万字符 | 同上（与 A 共用 1000 个配额） | ✅ | **很小**：同一个类，换 `target_model` 就行；可以和 A 用同一段样本各建一个音色做 A/B |
| C. `cosyvoice-v3-flash` / `v3-plus` / `v2` | 同上 | 同上 | v2 的样本只支持中、英；v3-plus 的复刻音色**不支持指令** | WebSocket | 见价格页（未逐个核实） | 同上 | ✅ | 不推荐，B 更新 |
| D. Qwen3-TTS-VC（`qwen3-tts-vc-2026-01-22` / `qwen3-tts-vc-realtime-2026-01-15`） | `qwen-voice-enrollment`，0.01 元/个 | 官方模型页写“5 s 以上”；Qwen 博客写 3 s | QwenCloud 模型页称同一音色可以输出 11 种语言 | `vc-realtime` 走 WebSocket；首包毫秒数未公布 | 非实时版 0.8 元/万字符（千问云国内站）；实时版北京人民币价**未查到**（国际站 0.13 美元/万字符） | 未查到 | ✅（enrollment 页列了北京） | 中：另一套 enrollment 接口和模型；**现在用的 `qwen3-tts-flash` 不能用复刻音色**（官方概述写明“复刻音色 不支持”） |
| E. MiniMax（百炼内的 `MiniMax/speech-2.8-turbo` / `hd`） | `action: voice_clone`；**首次合成时扣 9.9 元解锁费** | 10 s–5 min；≤20 MB；可用 WAV/MP3/M4A | MiniMax 官方 FAQ：`language_boost` **不影响**复刻音色的口音 | 百炼里只有 HTTP 接口（`multimodal-generation`），可以流式输出；不支持现在的 WebSocket 预建连 | turbo 2 元/万字符，hd 3.5 元/万字符 | 不占 1000 个配额；复刻需提供公网 URL | ✅（只有北京） | 中：新写一个 HTTP 会话类，并要求样本放在公网 URL |
| F. Qwen-Audio-Realtime / Omni / LiveTranslate | 也支持复刻 | — | Omni 的 `voice_clone_mode` 有 `crosslingual` 选项 | 端到端语音对话 / 同传模型 | 较贵（3.1-realtime-plus 音频输出 150 元/百万 Token） | — | ✅ | 大：要改动整条管线，不在本次范围 |

### 3.2 细节

**A. qwen-audio-3.1-tts-flash（推荐）**
- 2026-09-17 上线，定位“面向低延迟实时交互场景”。产品动态写道：“在声音复刻场景中，对于噪声、混响等复杂声学条件下具备更强鲁棒性”。这一点对用游戏耳麦录样本很重要。
- 复刻接口：`POST {ApiBaseUrl}/services/audio/tts/customization`，`model=voice-enrollment`，`input.action=create_voice`。
  - 必填：`target_model`、`prefix`（只能用字母和数字，≤10 个字符）、`audio`（公网 URL 或 `data:audio/wav;base64,...`；旧的 `url` 字段正在逐步废弃）。
  - 可选：
    - `language_hints`：数组，长度为 1，默认 `["zh"]`。标明**样本**的语种，标错时会被忽略，由服务端自动检测。
    - `max_prompt_audio_length`：取值 3–30 秒，默认 10。
    - `enable_preprocess`：降噪、增强和音量规整，默认关闭。官方建议“有背景噪音时建议开启；安静环境建议关闭以最大程度还原音色”。
    - `enable_volume_normalization`：响度规整。
  - 创建后会先进入**审核**：状态从 `DEPLOYING` 变为 `OK` 才能用，`UNDEPLOYED` 表示没通过。要用 `query_voice` 轮询。
  - 还支持 `list_voice`、`update_voice`（换样本但保留 ID）和 `delete_voice`。
- 音色绑定 `target_model`，“不能跨模型使用”。想在别的模型上用同一段样本，要再建一个音色（免费）。
- 合成：用法和系统音色一样，WebSocket `run-task` 的 `parameters.voice` 填复刻得到的 `voice_id`，`model` 必须等于创建时的 `target_model`。实时合成文档写道：“使用 `language_hints` 指定整体合成语言”，所以复刻音色合成英文时建议传 `language_hints: ["en"]`（目前 `VoiceCatalog.Resolve` 对 qwen-audio 不传）。复刻音色支持 `instruction`。注意规则“指令中指定的语种须与待合成文本的语种一致”，现有的英文风格指令符合这一条。
- 域名：文档推荐改用 `{WorkspaceId}.cn-beijing.maas.aliyuncs.com`，但“现有域名仍可正常使用”。`DashScopeConfig` 已经同时支持这两种。
- 有效期：百炼文档写“创建的音色默认长期有效”。但智能语音交互（ISI）旧文档写过“超过一年未使用的音色会下线”，两处说法不一致。建议应用在启动时用 `list_voice` 或 `query_voice` 检查音色是否还在。
- 限流：官方模型页写 RPM 180。有第三方文章说 TTS-flash 是“RPS 3”，**未核实**。我们一局只合成几十到几百句，即使加上备用请求也不会碰到这个上限。

**跨语种的证据汇总**（都不是对 qwen-audio-3.1 的直接官方结论）：
- 官方复刻文档区分了“参考音频支持的语种”和“合成语种”，合成时由 `language_hints` 或文本决定语种，没有要求两者一致。
- Qwen3-TTS 技术报告（arXiv 2601.15621）表 7：CV3-Eval 跨语种 zh→en 的混合错误率，Qwen3-TTS-12Hz-1.7B 为 2.77，CosyVoice3 为 2.98，CosyVoice2 为 6.47。说明开源同系列模型用中文参考音频合成英文时**可懂度**很好。但表里没有“口音”这项指标，测的也不是线上模型。
- 第三方汇总文章（yaoyouai）说 Qwen-Audio 3.1 “录一遍中文音色，能直接生成英文、日文或粤语”，但没有给出处，**未核实**。
- 反面证据：ElevenLabs、MiniMax 和 Cartesia 的文档都说复刻会保留样本的口音（见第 4 节）。**可以预期 qwen-audio 也会带中式口音**，轻重要靠实测。

**D. 关于 Qwen3-TTS-VC**：这是 2025-12 发布的 Qwen3-TTS 复刻版，有单独的 `qwen-voice-enrollment` 接口（`preferred_name`、`language` 等参数，0.01 元/个）和单独的 `qwen3-tts-vc*` 模型。2026 年下半年的百炼“语音合成概述”和“推荐模型”页面只推荐 qwen-audio-3.1 系列，也没有再提 qwen3-tts-vc，看起来已经是上一代。我们现在用的 `qwen3-tts-flash` 系统音色（Ryan 等）**不能**用复刻音色。所以没有必要再为 VC 单独接一套接口。

---

## 4. 其他云服务对比

| 服务 | 复刻样本 | 中文样本 → 英文 | 首包延迟 | 价格 | 国内访问与付款 | 接口与流式 | 条款与限制 |
|---|---|---|---|---|---|---|---|
| **百炼 qwen-audio-3.1-tts-flash**（对照） | 10–20 s | 未明说，需实测 | 官方无数字；现有系统音色实测合成首包约 300–400 ms | 免费复刻；合成按 Token 计费，每局约几分钱 | 国内直连；用现有账号 | WebSocket 双工，现成 | 上传声音须有权利人授权（百炼服务协议 7.4）；模型广场体验仅限本人声音 |
| **ElevenLabs**（IVC + Flash v2.5 / v4 Turbo） | IVC：每段 ≥5 s、合计 ≥10 s，推荐 1–2 分钟；PVC 需 30 分钟以上并做验证 | 能说，**但官方明确说会保留原口音**（“any voice can technically speak any language, it will retain its original accent”） | 官方：Flash ~75–100 ms，v4 Turbo ~100 ms（不含网络）；国内到美国的往返要另加，**未实测** | API 价格：Flash/Turbo 0.04 美元/千字符，v4/v3 0.08 美元/千字符；IVC 至少需要付费套餐（第三方说 Starter 6 美元/月起） | 不在官方封禁国家列表里，但有“其他未支持地区可能不可用”的条款；第三方说国内可能需要代理；需境外信用卡 | REST + WebSocket 流式 | 创建时须确认“有权利且已获同意”；生成的音频都能追溯到用户 |
| **Azure 个人声音**（Personal Voice） | 5–90 s 样本 + 本人**口述同意声明** | 支持约 100 种语言，按句自动识别语种 | 未查到具体数字 | 第三方说 24 美元/百万字符 + 600 美元/每月每千个配置文件，**未在官方价格页核实** | **Azure 中国（世纪互联）不提供**个人声音；全球版 API 需要提交申请，只批准特定用途 | Speech SDK / REST，支持流式 | 受限访问，只批准的用例可用；个人开发者分发的桌面软件基本拿不到权限 |
| **MiniMax**（官方平台，或者通过百炼） | 10 s–5 min | 支持 40+ 语种；官方 FAQ：“language_boost 不影响复刻音色的口音” | 第三方：speech-2.6 低于 250 ms；2.8 **未查到** | 9.9 元/音色（首次合成时扣）；turbo 2 元/万字符，hd 3.5 元/万字符 | 国内厂商，人民币付款；也可以直接用百炼账号 | 官方有 WebSocket（`/ws/v1/t2a_v2`）；百炼里只有 HTTP | 第三方实测：复刻后 7 天内没有正式合成，音色会被删除 |
| **火山引擎 豆包声音复刻**（ICL 2.0 / 大模型声音复刻） | 最短 5 s，建议 10–15 s | **官方明确支持**：“跨语种迁移：支持合成跨语种语音”；合成时用 `explicit_language: "en"` 指定。2026-12-01 发布的 Seed TTS 3.0 报道称同一音色可跨 100 多种语言使用 | 官方：“秒级完成复刻”；首包是第三方测得的，低于 300 ms 到 300–400 ms 不等 | **138 元/音色**（后付费，首次合成时扣）；ICL 2.0 每万字符 3 元；另有每并发每月 100 元（默认含 10 路） | 国内直连，人民币付款，需另开火山账号 | WebSocket 双向流式（自有的二进制帧协议） | 合成后音色锁定，不能再训练；试听的音色 7 天内没有正式调用会被删除 |
| **Cartesia**（Sonic-3.6） | IVC 10 s 起 | 能说，会保留口音；**另有 `/voices/localize` 接口**，可以把音色“本地化”成某种母语口音（如 `general-american`），生成一个新音色 | 官方说模型延迟低于 90 ms；第三方测得中位数 166–190 ms（含网络，美国） | Pro 5 美元/月起，按积分计费 | 海外服务，国内访问和付款情况未核实 | WebSocket 流式 | 是唯一一家把“换成母语口音”做成 API 的，值得关注，但同样有海外链路的问题 |

> 没有列入：Fish Audio（按 UTF-8 字节计费，s2.1-pro 15 美元/百万字节；没查到延迟和跨语种的数据）。OpenAI 等不对中国大陆开放的服务也没列。

**对比结论**：
- **口音**是所有方案的共同问题。只有火山（官方宣传“仅会说中文也能说地道英语”）和 Cartesia（localize 接口）专门针对它做了功能，其余厂商都明说或默认会保留原口音。
- 延迟：海外服务的模型本身更快，但从国内连过去要多一段跨境往返，还会抖动，实际未必比百炼快。百炼的复刻音色和现有系统音色走同一个模型，延迟应该基本一样（需实测）。
- 工作量和账号：只有百炼可以零新增账号、几乎零新增协议；火山需要新账号、新 Key 和一套新的二进制 WebSocket 协议，估计要多 2–3 天。

---

## 5. 接入方案草图（以方案 A 为准，B 作为 A/B 对照）

### 5.1 界面流程（“声音”页新增“用我的声音”卡片）

1. **说明与同意**（必须先勾选才能继续）
   - 文案要点：
     - “只能录你本人的声音”。
     - “录音会上传到阿里云百炼生成音色，生成后本机只保留音色 ID；样本音频默认不保存”。
     - “合成的英文会带一些你的口音”。
     - “请勿用于冒充他人”。
   - 保存同意时间和应用版本，写进 `CustomVoiceConfig`。
2. **录样本**
   - 用当前选定的麦克风（和按键说话用同一个设备），屏幕上提示朗读 2–3 段中文短文，合计约 20 秒。短文用完整句子，语速平稳。
   - 实时显示音量条。录完做检查：
     - 有效语音时长 ≥10 s（用现有 VAD）；
     - 最长停顿 ≤2 s；
     - 削波比例和信噪比。
     - 不合格就提示重录。
   - 可选项：“我能读英文 → 再录一段英文”（见第 7 节，作为降低口音的备选）。
3. **生成**
   - 按钮写“生成我的声音（免费）”。
   - 调用 `create_voice`，再轮询 `query_voice`，直到状态为 `OK`。
   - 如果是 `UNDEPLOYED`，提示“审核未通过，请换一段录音”。
4. **试听与对比**
   - 用复刻音色合成 3 句游戏英文（复用 `VoicePreview.EnglishSample`），同时提供“和 Ryan 对比”按钮。
5. **选用**
   - 音色列表顶部增加一组“我的声音”。风格选项（开黑口语、冷静报点）继续可用。
6. **管理**
   - 改名、重录（调用 `update_voice`，保留 ID）、删除（调用 `delete_voice`，同时删掉本地记录）。

### 5.2 代码改动

| 文件 | 改动 |
|---|---|
| `src/GVT.Core/Aliyun/VoiceCustomization.cs` | `CloneAsync` 增加 `languageHint`（默认 `zh`）、`enablePreprocess`、`maxPromptSeconds` 参数；新增 `QueryAsync(voiceId)`（返回 `DEPLOYING` / `OK` / `UNDEPLOYED`）、`WaitReadyAsync`（轮询加超时）、`UpdateAsync`、`ListAsync`。`PostAsync` 增加解析 `status` |
| `src/GVT.Core/Config/AppConfig.cs` | `CustomVoiceConfig` 增加 `Kind`（`Design` / `Clone`）、`SampleLanguage`、`CreatedAt`、`ConsentAt`、`Status` |
| `src/GVT.Core/Config/VoiceCatalog.cs` | `LoadCustom` 区分复刻音色和设计音色（复刻的显示为“我的声音”）；`Resolve` 对 `Kind=Clone` 的 qwen-audio / cosyvoice 音色传 `language_hints=["en"]` |
| `src/GVT.Core/Aliyun/CosyVoiceSession.cs` | 原则上不用改（已经会传 `voice`、`language_hints` 和 `instruction`）。只需确认复刻音色出错时（例如音色已被删除）错误信息足够清楚，能触发现有的备用请求和回退逻辑 |
| `src/GVT.Core/Audio/Devices.cs` 或新增 `SampleRecorder` | 基于 `CaptureSource` 录一段音频，重采样到 24 kHz 单声道 16 bit，裁掉首尾静音，输出 WAV 字节（20 s 约 960 KB，Base64 后约 1.3 MB，没超过 10 MB 的上限） |
| `src/GVT.App/MainWindow.xaml(.cs)` | 新增“用我的声音”卡片、录音对话框、同意勾选和管理操作（参照现有的 `DesignVoice_Click`） |
| `src/GVT.Replay/Program.cs` | 新增 `clone` 子命令，用于第 8 节的实测：读本机 WAV，在 A 和 B 上各建一个音色，批量合成测试句，记录首包延迟，并用 ASR 回识别算 WER |
| 回退 | 复刻音色不可用时（状态异常或已删除），自动退回用户之前选的系统音色，并弹 Toast 提示 |

不需要改的：`Services.PrepareTts` 的路由（qwen-audio 和 cosyvoice 本来就走 `CosyVoiceSession`），以及播放队列、虚拟声卡和延迟统计。

---

## 6. 成本估算

依据：`docs/plans/v1.0.3.md` 的统计，23 局共 1298 句“发送”，平均约 56 句一局。按每句英文约 40 个字符、合成音频约 2.5 秒估算，重度玩家按每局 300 句估算。

| 方案 | 一次性费用 | 每局 56 句 | 每局 300 句 | 说明 |
|---|---|---|---|---|
| **A. qwen-audio-3.1-tts-flash 复刻** | 0（创建免费） | 约 ¥0.02–0.04 | 约 ¥0.1–0.2 | 输出音频 Token 按每秒 12.5 或 25 个估算（官方换算规则**未核实**），12 元/百万 Token；输入文本 Token 可以忽略。**和现在用系统音色的费用一样** |
| B. cosyvoice-v3.5-flash 复刻 | 0 | 约 ¥0.18 | 约 ¥1.0 | 0.8 元/万字符 |
| E. MiniMax speech-2.8-turbo | ¥9.9 / 音色 | 约 ¥0.45 | 约 ¥2.4 | 2 元/万字符；中文字算 2 个字符，英文字母算 1 个 |
| 火山 ICL 2.0 | ¥138 / 音色 | 约 ¥0.67 | 约 ¥3.6 | 3 元/万字符；另有并发费（默认含 10 路，每路 100 元/月），**个人开发者是否必须购买未核实** |
| ElevenLabs Flash | 订阅约 6 美元/月起 | 约 0.09 美元 | 约 0.48 美元 | 0.04 美元/千字符 |
| 实测 spike | — | — | — | A 和 B 各建一个音色，各合成约 30 句：**不到 ¥0.5** |

加上备用请求（`TtsBackupAfterMs`，卡住时会并发再发一次），合成费用最多翻倍，仍然远低于现在每局 ¥1–5 的识别费用。

---

## 7. 风险

| 风险 | 影响 | 应对 |
|---|---|---|
| **中文样本复刻出的英文带浓重口音，或者发音不准** | 队友听不懂，比用系统音色还差 | ① 先做第 8 节的实测，不达标就不上线。② 提供“录一段英文样本”的选项，`language_hints=["en"]`。③ 音色列表里保留系统音色，可以随时切回。④ 如果都不行，再评估火山的跨语种复刻或 Cartesia 的 localize |
| 复刻音色的首包延迟比系统音色高 | 说完到出声变慢 | 实测时对比首包延迟的中位数和 p95；现有的备用请求逻辑照样生效 |
| 审核不通过（`UNDEPLOYED`），或者样本质量差 | 生成失败 | 录音前先做时长、停顿和削波检查；默认开启 `enable_preprocess`（游戏耳麦噪声大），提示换个安静环境重录 |
| 音色被平台下线（ISI 旧文档写过“一年不用即下线”） | 开局时合成失败 | 启动时调用 `query_voice` 检查；失败就退回系统音色并提示重新生成 |
| 1000 个音色的配额被占满 | 无法新建 | 重录时用 `update_voice` 而不是新建；删除时同步调用 `delete_voice` |
| 合规 | 百炼协议要求上传的声音必须有权利人授权 | 只允许录本人；必须勾选同意；本机不保存样本；README 写明数据流向 |
| 游戏平台 | COD 的语音会被 ToxMod 录音检测，执行的是 COD 行为准则 | 现在播的已经是 TTS，换成复刻音色并不改变“播放的是合成语音”这一点，没有查到准则专门禁止 TTS。不展开讨论 |
| 文档和模型更新太快 | 本报告的参数和价格可能过时 | 实现前再核对一次复刻和实时合成文档 |

---

## 8. 建议排期

| 阶段 | 内容 | 工作量 | 产出与判定 |
|---|---|---|---|
| 0. 实测 spike | 在 `GVT.Replay` 加 `clone` 子命令。用作者本人 20 秒安静环境下的中文录音（另外用 `logs/utterances` 里的游戏实录拼一段作对照），在 A（`qwen-audio-3.1-tts-flash`）和 B（`cosyvoice-v3.5-flash`）上各建一个音色，分别用 `language_hints` 为 `zh` 和 `en` 合成 30 句 COD 英文 | 0.5–1 天，花费不到 ¥0.5 | 记录首包延迟中位数和 p95、回识别 WER，导出 WAV 给作者和队友盲听。**按第 1 节的标准决定做不做，选 A 还是 B** |
| 1. 核心 | 补全 `VoiceCustomization`（状态轮询、更新、列表）；在 `CustomVoiceConfig` 中区分设计和复刻；`Resolve` 传 `language_hints`；加回退逻辑 | 1 天 | 单元测试：解析状态、音色不存在时的回退 |
| 2. 界面 | 同意说明 → 录音和质量检查 → 生成和轮询 → 试听对比 → 管理 | 1–1.5 天 | 手动走一遍完整流程 |
| 3. 收尾 | README 隐私说明、CHANGELOG、截图；开 2–3 局实测延迟和队友反馈 | 0.5 天 | 1.0.4 发布 |
| 备选 | 如果 A 和 B 的口音都不过关：评估火山 ICL 2.0（新账号、二进制 WebSocket 协议、每个音色 138 元） | 另加 2–3 天 | 需要先取消“合成只用百炼”的约定 |

合计：**实测通过后约 3–4 天**，建议放在 1.0.4，不占用 1.0.3 现在的范围。

---

## 9. 参考资料（均于 2026-12-04 访问）

**阿里云百炼**
- 音色复刻用户指南（支持的模型、样本要求、配额、计费）：https://help.aliyun.com/zh/model-studio/voice-cloning-user-guide
- 英文版 Voice cloning：https://www.alibabacloud.com/help/en/model-studio/qwen-tts-voice-cloning
- 声音复刻 HTTP API 参考（`language_hints`、`max_prompt_audio_length`、`enable_preprocess`、审核状态、域名）：https://help.aliyun.com/zh/model-studio/voice-clone-design-http-api
- 实时语音合成（WebSocket，复刻音色的 `instruction` 和 `language_hints`）：https://help.aliyun.com/zh/model-studio/realtime-tts-user-guide
- 语音合成概述（Qwen3-TTS 不支持复刻音色，qwen-audio-3.1 支持）：https://help.aliyun.com/zh/model-studio/tts-model
- qwen-audio-3.1-tts-flash 模型信息（价格、RPM）：https://help.aliyun.com/zh/model-studio/qwen-audio-3-1-tts-flash
- Qwen-Audio-3.1-TTS-Flash 上线公告（2026-09-17）：https://www.aliyun.com/product/news/30920
- cosyvoice-v3.5-flash 模型信息（0.8 元/万字符）：https://help.aliyun.com/zh/model-studio/cosyvoice-v3-5-flash
- qwen-voice-enrollment 模型信息：https://help.aliyun.com/zh/model-studio/qwen-voice-enrollment
- 声音复刻 API 参考（Omni、LiveTranslate，`voice_clone_mode=crosslingual`）：https://help.aliyun.com/zh/model-studio/qwen-omni-voice-cloning
- 声音复刻及声音设计实践：https://help.aliyun.com/zh/model-studio/voice-cloning-and-voice-design
- MiniMax HTTP API（百炼）：https://help.aliyun.com/zh/model-studio/minimax-synchronous-speech-synthesis-api
- 模型价格：https://help.aliyun.com/zh/model-studio/model-pricing
- 百炼服务特别说明、服务协议（声音授权条款）：https://help.aliyun.com/zh/model-studio/bailian-service-notes ，https://terms.alicdn.com/legal-agreement/terms/common_platform_service/20230728213935489/20230728213935489.html
- CosyVoice 声音复刻（ISI，“一年未使用下线”的说法）：https://help.aliyun.com/zh/isi/developer-reference/cosyvoice-sound-replica
- Qwen3-TTS 技术报告（表 2 首包延迟，表 7 跨语种）：https://arxiv.org/html/2601.15621v1
- Qwen3-TTS-VC 实时版（QwenCloud，11 种语言，0.13 美元/万字符）：https://www.qwencloud.com/models/qwen3-tts-vc-realtime-2026-01-15
- Qwen3-TTS-VC 非实时版（千问云，¥0.8/万字符）：https://www.qianwenai.com/models/qwen3-tts-vc-2026-01-22
- 第三方：Qwen-Audio 3.1 汇总（跨语种说法未核实）：https://www.yaoyouai.cn/news/379/qwen-audio-3-1-five-speech-models-guide/ ；DataLearner 价格页：https://www.datalearner.com/ai-models/pretrained-models/qwen-audio-3-1-tts-flash

**ElevenLabs**
- API 价格：https://elevenlabs.io/pricing/api
- 模型（延迟、语种）：https://elevenlabs.io/docs/models
- Instant Voice Cloning：https://elevenlabs.io/docs/product-guides/voices/voice-cloning/instant-voice-cloning
- 复刻音色能否跨语种（保留原口音）：https://elevenlabs.io/docs/help-center/product/core-capabilities/text-to-speech/can-i-use-the-same-cloned-designed-voice-across-languages
- 受限国家：https://elevenlabs.io/docs/help-center/legal/do-you-restrict-access-to-the-service-and-platform-for-any-specific-countries

**Azure**
- 个人声音概述：https://learn.microsoft.com/en-us/azure/ai-services/speech-service/personal-voice-overview
- 主权云（Azure 中国不支持个人声音）：https://learn.microsoft.com/zh-cn/azure/ai-services/speech-service/sovereign-clouds
- Microsoft Q&A（中国区不提供语音克隆）：https://learn.microsoft.com/en-us/answers/questions/5544816/azure-ai-speech-voice-cloning-service-is-not-avail
- 第三方价格（未在官方价格页核实）：https://knowara.com/ai-tools/voice/microsoft-azure-ai-speech/

**MiniMax**
- 定价（国内站）：https://platform.minimax.cn/docs/pricing/overview
- FAQ（`language_boost` 不影响复刻口音）：https://platform.minimax.io/docs/faq/about-apis
- T2A WebSocket：https://platform.minimax.io/docs/api-reference/speech-t2a-websocket
- 第三方实测（7 天删除、9.9 元扣费时机）：https://github.com/xiya-like/minimax-voice-clone

**火山引擎**
- 豆包语音计费说明：https://docs.volcengine.com/docs/6561/1359370?lang=zh
- 豆包语音产品简介（声音复刻，跨语种迁移）：https://docs.volcengine.com/docs/doubao-voice/product-overview-13?lang=zh
- 双向流式语音合成（`explicit_language`）：https://docs.volcengine.com/docs/DoubaoVoice/bidirectional-streaming-text-to-speech-websocket?lang=zh
- Seed TTS 3.0 报道（2026-12-01）：https://news.qq.com/rain/a/20261201A08VF800
- 第三方延迟测评：https://developer.volcengine.com/articles/7628812815666511908

**Cartesia / 其他**
- Localize Voice：https://docs.cartesia.ai/api-reference/voices/localize
- Sonic-3.6 汇总（第三方）：https://www.therundown.ai/tools/sonic-3-6
- Fish Audio 价格（第三方）：https://www.bitdoze.com/fish-audio-review/
- Call of Duty 语音审核 FAQ：https://support.activision.com/articles/call-of-duty-voice-chat-moderation

---

## 10. 1.0.6 上线后的“像不像”实测（2026-12-22）

> 起因：作者 2026-12-21 在 1.0.6 里录完“我的声音”，对局里听到的英文“和我本人一点都不像”。上面的 spike 只测了听不听得懂（回识别 WER）和首包延迟，**没测过像不像**。

### 10.1 方法（`GVT.Replay clone-sim` / `clone-score`）

- 指标：和“本人声纹”的余弦相似度。声纹模型用区分队友的同一个 CAM++ 中英双语模型（`models/speaker_campplus_zh_en.onnx`）。
- 本人声纹：2026-11-28、12-06 两天对局里我自己说的 288 句（send 录音，16 kHz）取平均。
- 上限：12-21 我自己说的话，每 6 句一组：中位数 **0.415**。下限：系统音色说英文（Andy、Kai、龙寒）：**-0.06～0.02**。
- 复刻样本：另一天（12-19 或 12-18）对局里最长、最干净的几句，拼成约 30 秒，按产品流程（`VoiceSample.ToUploadWav`）上传。每种做法合成同一组 12 句游戏英文，拼起来打分；`clone-score` 按句子重抽给 90% 区间（约 ±0.02～0.04）。
- **注意语言偏差**：参考录音全是中文，声纹模型会给“说中文的任何男声”多打 0.1～0.2 分（Andy 说中文 0.22、说英文 0.01）。所以只在英文里横向比较各种做法，不拿中文和英文比。

### 10.2 结果（英文，和本人声纹的相似度）

| 做法 | 样本 12-19 | 样本 12-18 | 作者在软件里实际录的音色 |
|---|---|---|---|
| **1.0.6：flash + 开黑口语指令 + `language_hints=en` + 1.22 倍速** | 0.21 | 0.26 | **0.29** |
| flash，不带指令，传 `en` | 0.21 | 0.31 | 0.39 |
| flash，不带指令，不传语种提示 | 0.25 | 0.32 | 0.38 |
| **1.0.7：flash，不带指令，不传语种提示，1.22 倍速** | — | — | **0.39** |
| flash，带指令，不传语种提示 | — | 0.23～0.25 | — |
| plus（`qwen-audio-3.1-tts-plus`），不带指令，不传语种提示 | **0.32** | **0.40** | 没法测（样本没在本机保存） |
| plus，带开黑口语指令 | 0.18 | 0.21～0.24 | — |
| cosyvoice-v3.5-flash / plus，不带指令 | 0.15 / 0.18 | — | — |
| 上传时降噪（`enable_preprocess`）开 vs 关 | 0.21 vs 0.21 | — | — |

首包中位数（不带指令）：系统音色约 420–470 ms，flash 复刻约 500–580 ms，plus 复刻约 770–810 ms。回识别 WER：不带指令 3–5%（12 句里约错 1 个词），带指令 0–2%，都在验收线内。

### 10.3 结论与 1.0.7 的改动

1. **“开黑口语”这类风格指令是“不像”的主因**：它把复刻音色拉向一个通用的“放松的游戏玩家”声音。作者实际录的音色去掉指令后从 0.29 升到 0.39，已接近“本人另一天说话”的 0.415。→ 复刻音色不再带风格指令（`VoiceCatalog.LoadCustom` 里 `SupportsStyle=false`）。
2. `language_hints=en` 对复刻音色没有帮助（4 组对比里不传都持平或略高，WER 也不变差）。→ 不再传。
3. plus 模型在两份样本上都比 flash 更像（+0.08），但每句慢约 0.2 秒，1.4 元/万字符（一局约几毛钱）。→ 新生成的“我的声音”默认用 plus（“更像我”开关，可关掉用 flash）；换模型重录时新建音色、审核通过后删旧的（音色绑定模型）。
4. 降噪开不开没区别；按官方建议，录音信噪比 ≥30 dB 时不让平台降噪，噪声大才开。
5. 上传前的重采样从线性插值改成 NAudio 的 WDL 重采样（有抗混叠，48→24 kHz 时 12 kHz 以上不再折回可听频段）。效果没单独测（样本不在本机），属于确定的信号处理修正。
6. 没做：CosyVoice（更不像）、MiniMax（每个音色 9.9 元，没有用户同意不测）、读英文样本（需要作者本人录英文才能测）。

数据和 WAV：`tmp/clone-sim-1`～`3`、`tmp/clone-sim-mine`（本机，不提交）。

---

## 11. 短句口音、长句走样、多录几句、情绪录音（2026-12-23，1.0.9）

> 起因：作者用 1.0.6 录的“我的声音”（flash）——短句“音色很对，但太像中式口语化英文”，长句“音色有偏差”。希望能多录几句，可以的话加情绪录音。

### 11.1 平台能做什么（查官方文档）

- `create_voice` 只收**一段**音频，没有“多段样本”或“情绪样本”参数；`max_prompt_audio_length` 最多 30 秒（默认 10）。
- 所以“多录几句”= 多段录音在本机拼成一段；“情绪录音”= 用激动的录音**另建一个音色**，喊得急时换用。

### 11.2 方法（`GVT.Replay clone-tune`）

- 相似度：同第 10 节（CAM++ 声纹，本人声纹取 2026-11-28、12-06 的 288 句；上限约 0.415）。
- 口音：让能听音频的 `qwen3.5-omni-plus` 按 1–10 分打分（10 = 美国本地人），短句每 3 句拼一组，每组听两遍。**先用系统音色校准**：Andy 短句 6.4、长句 8.8。也就是说短句上限只有 6.4 左右。
- 这个评分噪声大：同一份样本的长句分三次跑出 6.5 / 7.4 / 8.0。**差 1 分以内不算差别**，最终要靠耳朵。
- 固定 10 句短句、4 段长句，1.22 倍速。
- 样本来自作者另几天的对局录音拼接（不是按新提示句现录的）。

### 11.3 合成侧的改法（作者现有的 flash 音色）

| 做法 | 短句 相似度 / 口音 | 长句 相似度 / 口音 | 结论 |
|---|---|---|---|
| 现状（不带指令） | 0.385 / 5.4 | 0.360 / 5.9 | 基线（两次跑：短 5.0–5.4，长 5.1–6.2） |
| `language_hints=en` | 0.388 / 5.4 | 0.349 / 5.6 | 无效 |
| 语速 1.0 | 0.360 / 4.4 | 0.333 / 5.5 | 略差 |
| 长句拆开合成 | 0.378 / 5.4 | 0.366 / 5.3 | 无效，时长还变长 |
| 标签 `[fluent]` / `[casual]` | 0.39 / 4.4–4.8 | 0.34–0.36 / 5.1–5.5 | 无效；时长变长（疑似被读出来，没核实） |
| 各种措辞的指令（口音、流利、连读、随意，中英文共 10 种） | 0.21–0.25 / 多为 6.3 | 0.24–0.27 / 8.4–9.5 | 长句口音很轻了，但**明显不像本人** |

→ 合成侧没有“又像又地道”的做法。指令单独做成一个“地道”声音选项，用 `Pronounce like a native English speaker.`（长句口音分最高的一条）。

### 11.4 样本侧的改法

| 样本（模型，时长，挑法） | 短句 相似度 / 口音 | 长句 相似度 / 口音 |
|---|---|---|
| flash 20 秒（最长的几句） | 0.297 / 5.6 | 0.271 / 8.1 |
| plus 20 秒（同上） | 0.387 / 4.8 | 0.382 / 8.0 |
| plus 30 秒（同上） | 0.391 / 6.3 | 0.395 / 6.8 |
| plus 30 秒（音量平常的几句） | 0.419 / 4.8 | 0.419 / 8.0 |
| plus 30 秒（喊得响的几句） | 0.370 / 5.3 | 0.370 / 8.5 |
| flash 30 秒（喊得响的几句） | 0.300 / 4.8 | 0.350 / 8.6 |

走完整的新上传流程（裁静音、调音量到 −20 dB）再测“平常”样本：短 0.419 / 4.6，长 0.421 / 7.4，响度 −26.4 / −24.8 dB（作者现用声音 −23.7 / −24.5）。加“地道”指令：短 0.220 / 6.4，长 0.245 / 8.8。

- **长句走样**：plus 明显比 flash 稳（长句 0.27–0.36 → 0.38–0.42，长短句持平）。提升主要来自换 plus（1.0.7 起新录的默认就是 plus，作者的声音是 1.0.6 录的 flash）；30 秒、挑平常语气各再多一点（约 +0.01～0.03）。
- **短句口音**：重录**没有**改善（4.6–6.3，在噪声范围内）。只有指令能改，代价是不像。
- **音量**：样本不调音量时，输出约 −30 dB，比现用声音小一大截；调到 −20 dB 后基本持平。
- **延迟**：plus 首包约 720–980 ms（flash 约 450–690 ms），和第 10 节一致，慢约 0.2 秒。

### 11.5 情绪录音

用喊得响的样本另建音色：同样走上传流程时，比平常样本的输出响约 1.2 dB、短句基频高约 10 Hz（129 vs 118），相似度略低（0.38 / 0.36 vs 0.43 / 0.45）。差别有限，但和现有的“喊得急读快一点、响一点”叠加后可以用。当天做成过可选录音；用户听样品后决定**不做**（平台本来就不支持情绪样本），已从代码里撤掉。

### 11.6 试听结论（2026-12-23）

用户听了现用声音、新做法、新做法 + 地道、激动语气 4 段样品，认为新做法不错。现用声音（原版）、新做法、新做法 + 地道做成声音列表里的三个选项。用同一份样本重建音色，相似度新版 0.419 / 0.434、地道 0.214 / 0.230，和样品一致。

数据和 WAV：`tmp/tune-*`（本机，不提交）。临时建的测试音色都已删除。

**还没验证**：按新提示句现录（聊天语气 vs 念稿）的实际效果。

之后按用户反馈改了排版和叫法：三个版本合成一项“个人音色”（声音列表一张卡片，版本在下方单选），原版 → 经典版、新版 → 高保真版、地道 → 母语发音版。

## 12. 行内情绪标签（2026-12-26，1.1.1）

起因：用户希望译音带上情绪。`qwen-audio-3.1-tts` 支持直接写在合成文字里的控制标签（`[angry]`、`[excited]`、`[panicked]`、`[shouting]`、`[sad]`、`[amazed]`、`[sarcastic]` 等），从出现位置起生效，不需要另传参数（官方“实时语音合成”文档）。

方法（`GVT.Replay emotion`）：用现在发给队友的复刻音色，7 句话各合成几种做法，识别回听看标签有没有被念出来，量响度、基频和与本人发送录音的声纹相似度。两次结果接近，下表是第二次（每种情绪各一句，波动大）。

| 做法 | 平均时长 | 响度 | 基频 | 和本人相似度 | 标签被念出来 |
|---|---|---|---|---|---|
| A 现在的声音 | 3.14 s | -24.7 dB | 137 Hz | 0.434 | 0/7 |
| B 现在的声音 + 行内标签 | 3.58 s | -23.7 dB | 134 Hz | 0.468 | 0/7 |
| C 现在的声音 + 情绪指令 | — | — | — | 0.455 | — |

- 标签相对不带标签：激动、喊叫更响（-21.7 对 -23.2、-23.3 对 -26.6 dB），难过更慢更低（120 对 133 Hz），讽刺基频更低（113 对 127 Hz）。
- 日语、韩语合成时 `[panicked]`、`[shouting]` 同样没有被念出来。
- 结论：用行内标签，不用指令。声音像不像、情绪听起来对不对只能人耳判断（样品在本机 `samples/emotion/`，不提交）。

情绪从哪来：翻译时让模型顺带返回一个标签（只在发给队友且开关打开时追加这条要求），文字看不出情绪但喊得又响又急时按喊叫。抽查（`GVT.Replay emotion-labels`）：7 句情绪明显的话全部标对；最近 40 句实际发送的原话里 4 句带标签（“这把杀疯了”“加油”“天呐……”“像一个痴汉一样”），其余为平静。带这条要求时译文个别措辞会和不带时不同，没看到意思上的系统变化。
