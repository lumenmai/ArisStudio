# Aris Studio 爱丽丝工坊

<div align="center">

<img src="./Logo.jpg" width="720" alt="Aris Studio 爱丽丝工坊">

做你自己的碧蓝档案故事 | Make your own BlueArchive story

图标由 [無花果洋\_wzy](https://b23.tv/RbW7CyF) 制作

<br>

<img src="./demo.png" width="760" alt="Aris Studio 实机画面预览">

<sub>实机画面预览</sub>

</div>

## 项目简介

本项目基于 [Tualin14](https://github.com/Tualin14)（部长）原作 [ArisStudio](https://github.com/Tualin14/ArisStudio) 继续开发与重构。

完整介绍、快速上手指南与配套创作工具请访问 [官方网站](https://lumenmai.github.io/)。

## 获取与使用

**加入 QQ 群获取**：[点击加入 QQ 群（群号：1027254136）](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4)

- **使用手册（`使用手册.pdf`）**：图形化入门与操作指南，随群内文件附带。
- **完整指令手册（[Docs/COMMANDS.md](Docs/COMMANDS.md)）**：完整剧本语法、官方词表、素材目录结构与命令行参数参考。

如需从源码自行构建，见下方[「从源码构建 Windows 播放器」](#从源码构建-windows-播放器)。

> 本仓库 Releases 不提供安装包下载。

## 使用播放器完成的作品

> 圣诞首发示例作品将于 12 月 25 日上线，敬请期待。

## 问题反馈与交流

- **ArisStudio 播放器 Bug / 演出还原建议**：请在本仓库 **Issues** 提交（注明版本号、复现步骤或最小脚本文本；申请新官方效果请附游戏内出现位置）。
- **使用咨询与社区交流**：请直接 [加入 QQ 群（群号：1027254136）](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4)。

---

## 主要演进

- **引擎与渲染底座升级**：相较原作升级至新版 Unity LTS 与 Spine 4.2 运行时，支持 L2D 记忆大厅、SpineBG 动态背景、官方 8 槽位立绘队列与 20 种官方情绪气泡。
- **官方演出语义对齐**：逐项对齐官方排版、转场动画、BGM 循环与压低、选项分支以及结尾淡出表现。
- **独立编译器与热试播**：新增独立 NativeAOT 脚本编译器与 `PreviewBridge` 实时热试播桥接，提升预览与校验效率。
- **离线视频导出**：内置虚拟定帧离线 MP4 导出与离线混音管线，保证高分辨率下音画同步与零掉帧。

## 从源码构建 Windows 播放器

> [!WARNING]
> **Spine 运行库许可提醒**：公开源码仓库不包含 Spine 商业运行库源码或预编译二进制文件。开发者需自行确认符合 [Esoteric Software 的 Spine Runtimes 许可](https://esotericsoftware.com/spine-runtimes-license)，并按许可获取和使用运行库。

1. 安装 Unity `2022.3.62f3c1` 和 Windows Build Support 模块。
2. 使用该版本 Unity 打开仓库根目录，按 [spine-unity 官方指南](https://esotericsoftware.com/spine-unity-download) 将 `spine-unity 4.2.121`（含 `spine-csharp` 依赖）导入 `Assets/Spine/`，等待脚本编译完成。
3. 打开 **File → Build Settings**，确认已按顺序勾选 `Assets/Scenes/ArisStudio.unity` 和 `Assets/Scenes/Preview.unity`，目标平台选择 Windows / x86_64，点击 **Build** 输出到独立的空目录。
4. 将整个 [Public/](Public/) 目录复制到 `ArisStudio.exe` 旁并保留目录结构。界面与气泡贴图依次查找 `Extra/`、`Data/`、`Public/`。另行取得的素材按[指令手册](Docs/COMMANDS.md)放入同级的 `Data/`，切勿将已有素材的目录用作构建输出目录。
5. 中、日文默认字体及参考字体包放入 `Data/Fonts/`；缺少外置字体时播放器会回退到内置资源圆体。用户自定义字体放入 `Extra/Fonts/`。

## 独立编译器测试

安装 .NET 10 SDK 后，在仓库根目录运行以下命令即可执行基础测试（无需安装 Unity 或准备素材）：

```bash
dotnet run --project CompilerTools/Aris.Compiler.Tests
```

- 追加 `-- --runtime <播放器根目录>` 可检查参考表和素材索引（需提供 `Data/Tables/` 与 `AssetIndex/`）；再加 `--asset-index` 可使用索引代替本地媒体扫描。
- 设置环境变量 `ARIS_GOLDEN_DIR` 可启用快照比对。

## 贡献

如需提交 Pull Request，请先新建 Issue 询问确认，或直接加入 QQ 群沟通后再开始开发，并请遵循 [CONTRIBUTING.md](CONTRIBUTING.md) 贡献指南。

## Credits

- [Tualin14](https://github.com/Tualin14)（部长，原项目作者）
- [sanmusen214](https://github.com/sanmusen214)（三木森，配套编辑器 KeiEditor 参考了其 [arisstudio-blockly](https://github.com/sanmusen214/arisstudio-blockly)）
- [spine-unity](http://zh.esotericsoftware.com/spine-unity)
- [UnitySkipSplash](https://github.com/psygames/UnitySkipSplash)
- [Unity3dRichTextHelper](https://github.com/majecty/Unity3dRichTextHelper)

## 免责与版权说明

本项目为非官方同人创作工具，与 NEXON Games / Yostar 无任何官方关联。本仓库不包含且不分发任何第三方游戏原始美术、音频或数据资源，请确保仅使用您有权访问和使用的素材。

## License

- **ArisStudio 主程序**：GPL-3.0 © [Tualin14](https://github.com/Tualin14)（部长）（除下方单独声明的组件外，衍生自原项目，沿用 GPL-3.0，见根目录 `LICENSE`）。
- **独立脚本编译器模块**（`CompilerTools/`、`Assets/ArisStudio/Compiler/` 及 `Assets/ArisStudio/CompilerFingerprint.cs`）：Apache-2.0 © 2026 lumenmai（见 `CompilerTools/LICENSE` 与 `CompilerTools/NOTICE`）。

### 第三方许可

- [RichText.cs](Assets/ArisStudio/RichText.cs) 中源自 Unity3dRichTextHelper 的代码采用 MIT 许可，© 2018 Park Juhyung，完整许可见文件头。
- `Defeat.otf`（Noto Sans TC Medium）采用 [SIL OFL-1.1](Docs/licenses/OFL-1.1-Noto-Sans-TC.txt)，© 2014-2020 Adobe。
- `ResourceHanRoundedCN-Medium.ttf`（资源圆体）采用 [SIL OFL-1.1](Assets/ArisStudio/Components/TextArea/Resources/OFL-1.1-Resource-Han-Rounded.txt)，© 2018-2019 Cyano Hao，部分字形 © 2014、2015、2018 Adobe。
- Spine 运行库受 [Spine Runtimes 许可](https://esotericsoftware.com/spine-runtimes-license) 约束；构建或分发包含该运行库的程序前，需另行确认相应授权。
