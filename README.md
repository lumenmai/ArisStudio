# Aris Studio 爱丽丝工坊

<div align="center">

<img src="./Logo.jpg" width="800">

做你自己的碧蓝档案故事 | Make your own BlueArchive story

图标由 [無花果洋\_wzy](https://b23.tv/RbW7CyF) 制作

</div>

<img align="right" src="./demo.png" width="360">

## 本分支使用说明

本项目基于 [Tualin14 的 ArisStudio](https://github.com/Tualin14/ArisStudio) 继续开发。感谢原作者及上游贡献者。上游的[发行版](https://github.com/Tualin14/ArisStudio/releases)和[文档](https://github.com/Tualin14/ArisStudio/wiki)对应原项目，功能和指令可能与本分支不同。

- 构建本分支请参阅[从源码构建 Windows 播放器](#从源码构建-windows-播放器)。
- 剧本语法、素材目录和命令行参数见[指令与词表参考手册](Docs/COMMANDS.md)。将 UTF-8 剧本放入播放器旁的 `0Txt/`。
- 源码不含完整的 `Data/` 素材库。运行[示例剧本](0Txt/)前，请按剧本的 `load` 指令准备有权使用的素材。

# 来看看一些使用播放器完成的作品吧ヾ(≧▽≦\*)o

- [老师，一起来过年吧！](https://b23.tv/9UdXBxk)
- [游戏开发部要做 H-game？！](https://b23.tv/QaqP4Ew)
- [诺亚与优香与老师 1](https://b23.tv/rkZMNXg)
- [“最伟大的游戏”](https://b23.tv/z18G8Fs)
- [才羽绿的新年礼物 Part.1](https://b23.tv/V9oeqd5)

## 问题反馈

- 本分支的问题请在本仓库反馈，并注明使用的版本和复现步骤。
- 加入新效果，表情等内容请 **提供游戏内出现位置**
- 无法播放等问题请尽量提供 **相关文本**

# 从源码构建 Windows 播放器

公开源码仓库不包含 Spine 商业运行库源码或预编译二进制文件。开发者需自行确认符合 [Esoteric Software 的 Spine Runtimes 许可](https://esotericsoftware.com/spine-runtimes-license)，并按许可获取和使用运行库。

1. 安装 Unity `2022.3.62f3c1` 和 Windows 构建支持模块。
2. 用该版本的 Unity 打开仓库根目录。按 [spine-unity 官方指南](https://esotericsoftware.com/spine-unity-download) 将 `spine-unity 4.2.121`（含 spine-csharp 依赖）导入 `Assets/Spine/`，等待脚本编译完成。
3. 打开 **File → Build Settings**，确认已按顺序勾选 `Assets/Scenes/ArisStudio.unity` 和 `Assets/Scenes/Preview.unity`。选择 Windows、x86_64，点击 **Build**，输出到独立的空目录。
4. 将整个 [Public/](Public/) 目录复制到 `ArisStudio.exe` 旁，保留其目录结构。界面与气泡贴图依次查找 `Extra/`、`Data/`、`Public/`。另行取得的素材按[指令手册](Docs/COMMANDS.md)放入同级的 `Data/`。请勿将已有素材的目录用作构建输出目录。
5. 中、日文默认字体及参考字体包放入 `Data/Fonts/`。缺少可用的外置字体时，播放器回退到内置资源圆体。用户自定义字体放入 `Extra/Fonts/`。

## 独立编译器测试

安装 .NET 10 SDK，在仓库根目录运行 `dotnet run --project CompilerTools/Aris.Compiler.Tests`。基础测试无需安装 Unity 或准备素材。

- 追加 `-- --runtime <播放器根目录>` 可检查参考表和素材索引，需提供 `Data/Tables/` 与 `AssetIndex/`。再加 `--asset-index` 可使用索引代替本地媒体扫描。
- 设置环境变量 `ARIS_GOLDEN_DIR` 可启用快照比对。该目录应包含 `manifest.json`、`golden_output.json`、`missing_tables_output.json` 及清单列出的输入文件。输入路径默认相对于此目录，也可用 `ARIS_TEST_WORKSPACE` 指定输入根目录。省略 `--runtime` 时，参考表和索引也从 `ARIS_GOLDEN_DIR` 下读取。

# 贡献

- 需要: 更好的 UI，更好的还原动画

# Credits

- [spine-unity](http://zh.esotericsoftware.com/spine-unity)
- [UnitySkipSplash](https://github.com/psygames/UnitySkipSplash)
- [Unity3dRichTextHelper](https://github.com/majecty/Unity3dRichTextHelper)

# Licence

GPL-3.0 © [Tualin14](https://github.com/Tualin14/ArisStudio)

- ArisStudio 主程序（除下方单独声明的组件外）衍生自原项目，沿用 GPL-3.0（见根目录 `LICENSE`）。
- 独立脚本编译器模块（`CompilerTools/`、`Assets/ArisStudio/Compiler/` 及 `Assets/ArisStudio/CompilerFingerprint.cs`）由 `lumenmai` 独立开发，采用 Apache License 2.0 许可（见 `CompilerTools/LICENSE` 与 `CompilerTools/NOTICE`）。
  版权归属为 © 2026 lumenmai。

## 第三方许可

- [RichText.cs](Assets/ArisStudio/RichText.cs) 中源自 Unity3dRichTextHelper 的代码采用 MIT 许可，© 2018 Park Juhyung。完整许可见文件头。
- `Defeat.otf`（Noto Sans TC Medium）采用 [SIL OFL-1.1](Docs/licenses/OFL-1.1-Noto-Sans-TC.txt)，© 2014-2020 Adobe。
- `ResourceHanRoundedCN-Medium.ttf`（资源圆体）采用 [SIL OFL-1.1](Assets/ArisStudio/Components/TextArea/Resources/OFL-1.1-Resource-Han-Rounded.txt)，© 2018-2019 Cyano Hao，部分字形 © 2014、2015、2018 Adobe。
- Spine 运行库受 [Spine Runtimes 许可](https://esotericsoftware.com/spine-runtimes-license) 约束。构建或分发包含该运行库的程序前，需另行确认相应授权。
