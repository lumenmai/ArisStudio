# 贡献指南（CONTRIBUTING）

感谢你关注 **ArisStudio**。为了保持项目稳定、减少重复劳动，请按以下流程参与贡献。

## 1. 提交前先沟通

如需提交 Pull Request，请**先新建 Issue 询问确认**，或直接 [加入 QQ 群（群号：1027254136）](https://qm.qq.com/cgi-bin/qm/qr?k=1Ry16XfQDjXVWRf0gzDsc4kOgNePIhJI&jump_from=webapi&authKey=GJPU3AhGYtMF3uCpyjrovmI0I2lWJr0NlhQyoYsMLgxtu+Rw1sc+n9OgTnW2QEm4) 沟通后再开始开发，以免与现有计划冲突或出现方向偏差。

## 2. 开发环境

- **Unity 播放器**：安装 Unity `2022.3.62f3c1` 及 Windows Build Support 模块，并按 [Esoteric Software Spine Runtimes 许可](https://esotericsoftware.com/spine-runtimes-license) 自行获取与导入 `spine-unity 4.2.121`（含 `spine-csharp` 依赖）至 `Assets/Spine/`。
- **独立编译器（`CompilerTools/`）**：安装 `.NET 10 SDK`（运行编译器基础测试无需安装 Unity 或准备素材）。

## 3. 提交红线

请勿提交以下内容：

- `Assets/Spine/` 及其预编译二进制文件或运行库源码。
- 任何第三方游戏原始美术、音频、视频、模型或表数据资源。
- 本机绝对路径、个人测试剧本或临时导出产物。
- 未经确认直接修改既有 `.unity` 场景文件，或改动现有 `.meta` 文件的 GUID。新增资源文件时请一并提交 Unity 自动生成的对应 `.meta` 文件。

## 4. 行为基准与验收

- 剧情演出效果（排版、动画、转场、立绘队列、音频淡入淡出、结局等）以原版客户端表现为基准。
- 涉及动画、淡入淡出、转场或 UI 过渡的改动，请在 PR 中附上**过渡过程帧**验证（而不仅是首帧或末帧），确保无异常闪烁、变灰或穿帮等中间态。

## 5. 提交前自检

1. **编译器测试**：在仓库根目录运行以下命令并确认通过：
   ```bash
   dotnet run --project CompilerTools/Aris.Compiler.Tests
   ```
2. **Unity 构建**：输出到独立的空目录（切勿直接指向包含 `Data/` 的运行目录），确认构建日志中零 `missing script`、零 `CS` 编译错误。
3. **文档同步**：若改动涉及剧本指令语法、默认参数、词表或播放语义，请同步更新 `Docs/COMMANDS.md`。

## 6. 许可说明

提交贡献即表示你同意你的代码按对应模块的许可证发布：

- **ArisStudio 主程序**（除下方单独声明的模块外）：`GPL-3.0`（见根目录 `LICENSE`）。
- **独立脚本编译器模块**（`CompilerTools/`、`Assets/ArisStudio/Compiler/` 及 `Assets/ArisStudio/CompilerFingerprint.cs`）：`Apache-2.0`（见 `CompilerTools/LICENSE` 与 `CompilerTools/NOTICE`）。
