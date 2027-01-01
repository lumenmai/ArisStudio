# Aris Studio

<div align="center">

[简体中文](README.md) | English

<img src="./Logo.jpg" width="720" alt="Aris Studio">

Make your own Blue Archive story

Icon by [無花果洋\_wzy](https://b23.tv/RbW7CyF)

<br>

<img src="./demo.png" width="760" alt="Aris Studio live preview">

<sub>In-engine preview</sub>

</div>

## About

ArisStudio is a player for fan-made stories inspired by Blue Archive. It supports plain-text scripts, character animation, scene transitions, branching dialogue, and video export. The companion editor, KeiEditor, lets you work with blocks or text and start playback from a selected line.

**[lumenmai](https://github.com/lumenmai)** develops and maintains this version of Aris Studio, building on the original [ArisStudio](https://github.com/Tualin14/ArisStudio) by [Tualin14](https://github.com/Tualin14).

[Project website](https://lumenmai.github.io/) · [Getting started and FAQ](https://lumenmai.github.io/#/guide) · [Script reference](Docs/COMMANDS.md)

## Installation

The current 64-bit Windows build is available to testers in our [QQ group](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4). The group files include the installer and an installation and upgrade guide in Chinese. Installers are currently unavailable on GitHub Releases.

## First playback

1. Open KeiEditor and select **新建剧本** (New Script). Choose the **Kei的故事** template and enter a filename.
2. Open **资源中心 → 本剧本缺失资源** and select **下载所选资源** to download the missing assets. To use an offline pack, select **导入资源包**.
3. Select **从头试播** to play the script from the beginning in ArisStudio.

The player folder includes an illustrated guide in Chinese, `使用手册.pdf`. See [COMMANDS.md](Docs/COMMANDS.md) for script syntax, asset directories, and command-line options.

## Features

- **Characters and staging** — Place characters in eight positions across two rows. Coordinate entrances, movement, expressions, Spine animations, and reaction bubbles.
- **Scenes** — Combine static and animated backgrounds, Memorial Lobbies, camera moves, effects, and transitions.
- **Dialogue and branches** — Write dialogue, narration, and subtitles. Add choices, jump to a scene, or continue in another script.
- **Audio and export** — Set music loops and volume levels, add sound effects and voices, and render a chosen route to MP4 with mixed audio.
- **Developer tools** — Check scripts with the standalone .NET compiler and start playback from an editor through `PreviewBridge`.

## Community Works

<div align="center">

<a href="https://www.bilibili.com/video/BV16bSHziEw3/">
  <img src="./showcase-bili.jpg" width="640" alt="Showcase Short Film — Player Two on Holy Night (Bilibili)">
</a>

<br>

[Showcase Short Film — "Player Two on Holy Night" / 《圣夜的二号玩家》 (Watch on Bilibili ↗)](https://www.bilibili.com/video/BV16bSHziEw3/)

</div>

## Feedback and support

For installation help and creative discussion, join our [QQ group](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4). To report a player issue, please include the version, steps to reproduce, and the result you saw. A short script that reproduces the issue is especially helpful. For requests about an in-game effect, please identify the scene where it appears.

## Contributing

Before opening a Pull Request, please open an Issue or ask in the QQ Group to confirm the scope first, and follow [CONTRIBUTING.md](CONTRIBUTING.md).

## Credits

- [Tualin14](https://github.com/Tualin14) (Original creator of ArisStudio)
- [sanmusen214](https://github.com/sanmusen214) (Companion editor KeiEditor drew inspiration from [arisstudio-blockly](https://github.com/sanmusen214/arisstudio-blockly))
- [spine-unity](http://zh.esotericsoftware.com/spine-unity)
- [UnitySkipSplash](https://github.com/psygames/UnitySkipSplash)
- [Unity3dRichTextHelper](https://github.com/majecty/Unity3dRichTextHelper)

## Disclaimer

This is an unofficial fan-made creation tool and is not affiliated with NEXON Games or Yostar. This repository does not contain or distribute any third-party game art, audio, or data assets. Please make sure you only use assets you have the right to access and use.

## License

### ArisStudio Player · GPL-3.0

- Original project © [Tualin14](https://github.com/Tualin14)
- Subsequent development and new features © [lumenmai](https://github.com/lumenmai)

[lumenmai](https://github.com/lumenmai) has continued to develop and maintain this version of ArisStudio since December 2026. The player remains licensed under the [GNU GPL v3.0](LICENSE).

### Standalone Script Compiler · Apache-2.0

© [lumenmai](https://github.com/lumenmai)

This module includes `CompilerTools/`, `Assets/ArisStudio/Compiler/`, and `Assets/ArisStudio/CompilerFingerprint.cs`. See [CompilerTools/LICENSE](CompilerTools/LICENSE) and [CompilerTools/NOTICE](CompilerTools/NOTICE).

### Third-Party Licenses

- Code derived from Unity3dRichTextHelper in [RichText.cs](Assets/ArisStudio/RichText.cs) is licensed under the MIT License, © 2018 Park Juhyung (see file header).
- `Defeat.otf` (Noto Sans TC Medium) is licensed under [SIL OFL-1.1](Docs/licenses/OFL-1.1-Noto-Sans-TC.txt), © 2014-2020 Adobe.
- Resource Han Rounded CN (Regular, Medium and Bold) is licensed under [SIL OFL-1.1](Assets/ArisStudio/Components/TextArea/Resources/OFL-1.1-Resource-Han-Rounded.txt), © 2018-2019 Cyano Hao, with portions © 2014, 2015, 2018 Adobe.
- The Spine runtime is governed by the [Spine Runtimes License](https://esotericsoftware.com/spine-runtimes-license); verify licensing terms before building or distributing binaries containing the Spine runtime.
