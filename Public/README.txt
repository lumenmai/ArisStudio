Public · 备用界面与气泡贴图

使用套件安装后无需另行配置。手动部署播放器时，请将整个 Public 文件夹放在 ArisStudio.exe 所在目录，与 Extra 和 Data 并列。

播放器依次从 Extra 和 Data 查找对应贴图。两个目录均未提供时，才使用 Public 中的 PNG 文件。

Public/ 收录 ArisStudio 原创界面和气泡贴图，可按仓库 LICENSE 随开源项目自由分发。

如需重新生成贴图，请先安装 Pillow，再从 ArisStudio 源码仓库根目录运行以下命令。

python Tools/generate_public_fallback_assets.py
