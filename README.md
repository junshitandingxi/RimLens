# RimLens v1.0 — 环世界 Mod 可视化换装与资产体检仪

**RimLens** 是一款基于 `.NET 9 + WPF` 的 Windows 桌面工具，专为 **RimWorld（环世界）** Mod 作者和玩家打造：**免启动游戏**，几秒钟内完成 Mod 资产体检、外星人/类人/动物/机械族贴图比例对齐与 RPG 换装预览。

> **A fast, standalone Windows desktop tool (.NET 9 + WPF) for RimWorld mod authors**: inspect XML Defs, textures, translations, and references without booting the game, and visually align apparel, hair, weapons, alien races, animals, and mechanoids with mouse drag & scroll wheel scaling.

---

## 核心特性（v1.0）

### ✨ 双模式启动（随时一键互切）
- **傻瓜换装模式（零代码）**：彻底隐藏 XML 与报错细节，只保留选 Mod、大图标衣柜、RPG 换装大舞台与动态 RPG 装备栏。
- **专业体检模式（开发者排错）**：完整呈现 XML 语法与 `ParentName` 继承链、贴图完整度、多语言翻译覆盖、跨 Def 断链、Patch 校验、孤立废图与 Markdown/CSV 体检报告导出。

### 👕 RPG 傻瓜换装室（类人 / 动物 / 机械族三合一）
- **自动发现全部 Mod 来源**：自动探测本地 Steam 环世界目录、`RimWorld/Mods`、Steam 创意工坊（`294100`）与本地开发工作区，多线程秒级索引上千个 Mod。
- **多 Mod 同时叠加加载**：点 `+ 叠加 Mod` 可同时加载 2 个、3 个甚至更多 Mod（如外星人种族 Mod + 服装 Mod + 武器 Mod）混搭试穿与修改。
- **动态可扩展 RPG 装备栏**：按当前加载 Mod 真实存在的 `ApparelLayerDef` 与 `bodyPartGroups` 动态生成装备槽位（支持主槽位实心高亮 + 连体甲多部位覆盖虚影，兼容 `BackPack`、`OuterClothing`、`Accessories`、发型 `HairDef` / 胡须 `BeardDef` 等任意自定义层）。
- **Character Editor 式丝滑交互**：
  - 鼠标左键直接拖动贴合位置、滚轮直接放大缩小、`Shift+滚轮` 旋转武器角度
  - `◀` / `▶` 与 `A` / `D` 快速四向转身、`🎲 随机穿`、`👁️ 裸体对比`、智能替换同层同部位冲突衣物、套装快照保存/恢复
- **原版渲染树 + 外星人全局体型标准库**：
  - 原生解析 `<alienRace><graphicPaths>`、`<headOffset>`、`PawnRenderNodeProperties` 与 HAR `bodyAddons`（耳朵、尾巴、角等附件精准绑定到头/身锚点）
  - 支持 **`🌐 扫全库种族`** 一键收录本地全部 Mod 的成年种族底图，也支持开发者 **`+ 自建种族`** 添加新种族贴图
  - 内置以人物为中心的比例刻度辅助线（`0.8× / 1.0× / 1.2× / 1.5×`，可在设置中自定义）
- **🐾 动物 & 🤖 机械族模式**：
  - 支持动物多成长阶段（幼年/少年/成年）与活体/雌性/骨架切换、人类身高参照、滚轮调 `drawSize`
  - 支持机械族调大小以及直接把装备/武器拖到机械族身上试穿
- **双保存选项**：支持 **`📋 复制剪贴板`** 或 **`💾 写入原 Mod`**（保留原 XML 注释与排版，首次写入自动生成 `.rimlens.bak` 备份）。
- **⚙️ 全局总设置**：路径、启动模式、刻度线档位、滚轮灵敏度、Alpha/缩放体检阈值、写入备份策略一站式可调。

---

## 快速使用

### 方式 1：直接下载（推荐）
前往本仓库右侧 **[Releases](../../releases)** 页面，下载 `v1.0.0` 中的单文件 **`RimLens.exe`**，双击即可运行（无需安装 .NET 运行库）。

### 方式 2：从源码编译与打包
环境要求：Windows 10/11 + [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

```powershell
# 编译并运行单元测试
dotnet build RimLens.sln -c Release
dotnet test RimLens.sln -c Release --no-build

# 一键打包自包含单文件 exe（输出到 dist\win-x64\RimLens.exe）
.\publish.ps1
```

## 开源协议
本项目基于 [MIT License](LICENSE) 开源。
