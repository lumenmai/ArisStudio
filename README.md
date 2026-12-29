# Aris Studio 爱丽丝工坊

<div align="center">

简体中文 | [English](README.en.md)

<img src="./Logo.jpg" width="720" alt="Aris Studio 爱丽丝工坊">

做你自己的碧蓝档案故事 | Make your own BlueArchive story

图标由 [無花果洋\_wzy](https://b23.tv/RbW7CyF) 制作

<br>

<img src="./demo.png" width="760" alt="Aris Studio 实机画面预览">

<sub>实机画面预览</sub>

</div>

## 项目简介

本版由 **[lumenmai](https://github.com/lumenmai)** 在 [Tualin14](https://github.com/Tualin14) 的原作 [ArisStudio](https://github.com/Tualin14/ArisStudio) 基础上继续开发和维护。

完整介绍、上手教程与配套工具见 [项目主页](https://lumenmai.github.io/)。

## 获取与使用

**加入 QQ 群获取**：[点击加入 QQ 群](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4)

- **使用手册（`使用手册.pdf`）**：图形化入门与操作指南，随群内文件附带。
- **完整指令手册（[Docs/COMMANDS.md](Docs/COMMANDS.md)）**：完整剧本语法、官方词表、素材目录结构与命令行参数参考。

> 本仓库 Releases 不提供安装包下载。

## 使用播放器完成的作品

<div align="center">

<a href="https://www.bilibili.com/video/BV16bSHziEw3/">
  <img src="./showcase-bili.jpg" width="640" alt="《圣夜的二号玩家》— 平安夜，被爱丽丝借走了一整晚（Bilibili）">
</a>

<br>

[《圣夜的二号玩家》— 平安夜，被爱丽丝借走了一整晚（前往 Bilibili 观看 ↗）](https://www.bilibili.com/video/BV16bSHziEw3/)

</div>

## 问题反馈与交流

- **ArisStudio 播放器 Bug / 演出还原建议**：请在本仓库 **Issues** 提交（注明版本号、复现步骤或最小脚本文本；申请新官方效果请附游戏内出现位置）。
- **使用咨询与社区交流**：请直接 [加入 QQ 群](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4)。

---

## 主要演进

- 升级至 Unity LTS 与 Spine 4.2，支持记忆大厅 L2D、Spine 动态背景、前/后排 8 槽位立绘与 20 种官方情绪气泡。
- 对齐游戏内的对话排版、转场、BGM 循环与压低、分支选项和结尾过场表现。
- 新增独立 .NET 剧本编译器与实时预览接口（`PreviewBridge`），支持边写边播和离线校验。
- 内置离线视频导出与混音，无需录屏即可稳定输出高分辨率 MP4。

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

### ArisStudio 主程序 · GPL-3.0

- 原始项目 © [Tualin14](https://github.com/Tualin14)
- 后续开发与新增功能 © [lumenmai](https://github.com/lumenmai)

本项目基于原版 ArisStudio，由 [lumenmai](https://github.com/lumenmai) 自 2026 年 12 月起持续开发与维护，主程序遵循 [GNU GPL v3.0](LICENSE) 许可证。

### 独立脚本编译器模块 · Apache-2.0

© [lumenmai](https://github.com/lumenmai)

该模块包括 `CompilerTools/`、`Assets/ArisStudio/Compiler/` 及 `Assets/ArisStudio/CompilerFingerprint.cs`，详见 [CompilerTools/LICENSE](CompilerTools/LICENSE) 与 [CompilerTools/NOTICE](CompilerTools/NOTICE)。

### 第三方许可

- [RichText.cs](Assets/ArisStudio/RichText.cs) 中源自 Unity3dRichTextHelper 的代码采用 MIT 许可，© 2018 Park Juhyung，完整许可见文件头。
- `Defeat.otf`（Noto Sans TC Medium）采用 [SIL OFL-1.1](Docs/licenses/OFL-1.1-Noto-Sans-TC.txt)，© 2014-2020 Adobe。
- 资源圆体简中 Regular、Medium、Bold采用 [SIL OFL-1.1](Assets/ArisStudio/Components/TextArea/Resources/OFL-1.1-Resource-Han-Rounded.txt)，© 2018-2019 Cyano Hao，部分字形 © 2014、2015、2018 Adobe。
- Spine 运行库受 [Spine Runtimes 许可](https://esotericsoftware.com/spine-runtimes-license) 约束；构建或分发包含该运行库的程序前，需另行确认相应授权。
