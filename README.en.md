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

**[lumenmai](https://github.com/lumenmai)** develops and maintains this version of Aris Studio, building on the original [ArisStudio](https://github.com/Tualin14/ArisStudio) by [Tualin14](https://github.com/Tualin14).

For the full overview, quick-start guide, and companion tools, visit the [project website](https://lumenmai.github.io/).

## Getting Started

**Download via QQ Group**: [Join QQ Group](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4)

- **User Manual (`使用手册.pdf`)**: Visual getting-started guide included in the group package.
- **Command Reference ([Docs/COMMANDS.md](Docs/COMMANDS.md))**: Full script syntax, official vocabularies, asset folders, and CLI flags.

> Installers are not distributed via GitHub Releases.

## Community Works

<div align="center">

<a href="https://www.bilibili.com/video/BV16bSHziEw3/">
  <img src="./showcase-bili.jpg" width="640" alt="Showcase Short Film — Player Two on Holy Night (Bilibili)">
</a>

<br>

[Showcase Short Film — "Player Two on Holy Night" / 《圣夜的二号玩家》 (Watch on Bilibili ↗)](https://www.bilibili.com/video/BV16bSHziEw3/)

</div>

## Feedback & Support

- **Player bugs & official-parity reports**: Open an issue in **Issues** (include the version, reproduction steps or minimal script snippet; for new official effects, note where they appear in-game).
- **General usage & community discussion**: [Join the QQ Group](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4).

---

## Key Improvements

- Upgraded to Unity LTS and Spine 4.2, adding Memorial Lobby L2D, Spine dynamic backgrounds, official 8-slot front/back character staging, and all 20 official emoticon bubbles.
- Aligned dialogue layout, transitions, BGM looping/ducking, branching choices, and ending sequences with the official client.
- Added a standalone .NET script compiler and a live preview bridge (`PreviewBridge`) for instant playback and offline script checks.
- Built-in offline MP4 video export and audio mixing for smooth, high-resolution output without screen recording.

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
