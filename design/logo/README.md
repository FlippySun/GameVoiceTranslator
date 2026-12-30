# logo 素材

同一套设计的几个版本，原样保存（2048×2048）。`main.png` 是现在用的主 logo，其余留给以后的变体转换动效。

| 文件 | 样子 | 原文件名 |
|---|---|---|
| `main.png` | 主 logo：圆角箭头，自带深色圆角方块（四角是白底） | `6b84e99f732d60de059b16f96a169e42.png` |
| `variant-bold.jpeg` | 粗弧、直角箭头 | `1.jpeg`（与 `Gemini_Generated_Image_5522a0c9ff28fb17.jpeg` 完全相同） |
| `variant-thin.jpeg` | 细弧 | `Gemini_Generated_Image_5522a0c9ff28fb17 (1).jpeg` |
| `variant-bubble.jpeg` | 圆头弧加气泡尾巴 | `2.jpeg` |

换主图或重做应用图标，在仓库根目录运行：

```
dotnet run --project tools/IconGen
```

这几张都是位图。界面里的变形动效用的是按它们重画的矢量形状，在 `src/GVT.Web/src/components/logo.tsx` 的 `LOGO_SHAPES`；换图后那里也要跟着改。
