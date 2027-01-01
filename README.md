# Aris Studio 爱丽丝工坊

<div align="center">

简体中文 | [English](README.en.md)

<img src="./Logo.jpg" width="720" alt="Aris Studio 爱丽丝工坊">

写下你的《碧蓝档案》故事 | Make your own Blue Archive story

图标由 [無花果洋\_wzy](https://b23.tv/RbW7CyF) 制作

<br>

<img src="./demo.png" width="760" alt="Aris Studio 实机画面预览">

<sub>实机画面预览</sub>

</div>

## 项目简介

ArisStudio 是一款用于《碧蓝档案》同人剧情创作的播放器，支持 TXT 剧本、角色动画、场景切换、分支选项与视频导出。配合 KeiEditor，可以通过积木或源码编写剧本，随时从指定位置试播。

本版由 **[lumenmai](https://github.com/lumenmai)** 在 [Tualin14](https://github.com/Tualin14) 的原作 [ArisStudio](https://github.com/Tualin14/ArisStudio) 基础上继续开发和维护。

[项目主页](https://lumenmai.github.io/) · [上手与问答](https://lumenmai.github.io/#/guide) · [剧本指令手册](Docs/COMMANDS.md)

## 获取与安装

当前版本面向 Windows 64 位系统，正在 [QQ 群「Kei的小伙伴们」](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4) 内测。群文件提供安装包和《安装与升级指南》。本仓库的 Releases 暂不提供安装包。

## 首次试播

1. 安装后打开 KeiEditor，在欢迎页点击「新建剧本」，选择「Kei的故事」模板并输入文件名。
2. 打开「资源中心 → 本剧本缺失资源」，点击「下载所选资源」。已有离线素材包时，可通过「导入资源包」导入。
3. 素材准备完成后，点击「从头试播」，在 ArisStudio 中查看演出效果。

图文教程见播放器目录下的 `使用手册.pdf`。剧本语法、素材目录和命令行参数可查阅 [COMMANDS.md](Docs/COMMANDS.md)。

## 主要功能

- **角色与舞台**　支持前后排共 8 个站位、多人登场、角色移动、表情切换、Spine 动画和情绪气泡。
- **场景与演出**　支持静态背景、动态背景、记忆大厅、镜头移动、画面特效和转场。
- **对白与分支**　可编排对白、旁白、字幕和分支选项，设置剧情跳转与剧本切换。
- **声音与导出**　支持音乐循环、音量调整、音效和语音播放。可按选定的分支路线离线导出带混音的 MP4 视频。
- **开发接口**　提供独立的 .NET 剧本编译器和 `PreviewBridge` 试播接口，便于检查剧本和接入编辑工具。

## 使用播放器完成的作品

<div align="center">

<a href="https://www.bilibili.com/video/BV16bSHziEw3/">
  <img src="./showcase-bili.jpg" width="640" alt="《圣夜的二号玩家》— 平安夜，被爱丽丝借走了一整晚（Bilibili）">
</a>

<br>

[《圣夜的二号玩家》— 平安夜，被爱丽丝借走了一整晚（前往 Bilibili 观看 ↗）](https://www.bilibili.com/video/BV16bSHziEw3/)

</div>

## 问题反馈与交流

安装、使用及创作问题欢迎在 [项目 QQ 群](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4) 交流。播放器问题和演出建议可提交至本仓库的 Issues。反馈时请注明软件版本、复现步骤和实际表现。如方便，请附上能复现问题的简短剧本。建议补充游戏中的演出效果时，也请注明对应的剧情位置。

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
