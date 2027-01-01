# ArisStudio 指令与词表参考手册（COMMANDS）

> **文档定位**：本文档为 **ArisStudio 引擎客观指令语法与官方词表参考手册**，面向人类创作者与 AI Agent 共读，随 ArisStudio 源码仓库同步维护。关于剧本创作方法论、个人导演偏好与 `AssetIndex/` 查询流程，请另阅运行包根目录的 `AI_GUIDE.md`（不纳入源码仓库）。

---

## 1. 脚本结构与资源加载

ArisStudio 剧本为 UTF-8 编码纯文本文件（存放于 `0Txt/*.txt`），按行顺序解析执行。

- **注释与空行**：以 `//` 开头的整行视为注释；空白行自动忽略。
  - 在 `load end` 之后的正文区，KeiEditor 将以下三类独立的 `//` 注释行识别为「剧情主线块」的分界头。普通注释（如 `// 切 BGM`）保留为注释块，不触发分块。ArisStudio 播放器忽略上述所有注释。
    - **围栏式**：`// === 标题 ===`（新建主线块的默认格式）或 `// --- 标题 ---`。两端各用至少 2 个 `=` 或至少 3 个 `-`。
    - **编号竖线式**：`// 1 | 标题` 或 `// 01｜标题`。编号为 1～3 位数字，竖线可用半角或全角。
    - **场幕头式**：如 `// 第一场：夏莱办公室 · 圣诞夜`、`// 第2幕：重逢`、`// 场景 1：出发`、`// Scene 1: 出发`。`第…场/幕/章/节/段`（中文或阿拉伯数字）、`场景 N` 或 `Scene N`（N 为阿拉伯数字）与标题之间用 `：`、`:`、`|`、`｜`、`-` 或空格分隔。
- **标准三段式结构**：
  1. **资源预加载区**：显式声明 `load ...` 与角色档案 `char ...`。
  2. **加载结束标记**：`load end`（当存在显式 `load` 区块时用于结束预加载阶段）。
  3. **正文演出区**：节拍设置、场景调度、角色演出、对话、分支、L2D 与结局指令。

### 1.1 预加载指令一览

| 指令语法 | 资源目录 / 解析规则 | 说明 |
| :--- | :--- | :--- |
| `load bg <id> <filename>` | `Data/Image/Background/` | 预加载背景图（`.jpg` / `.png` / `.jpeg`） |
| `load pic <ID> bg/cover <文件名> layer=bg/mg/fg` 或用 `z=<数值>` 替代图层预设 | 选择 `bg` 或 `cover` 的静态素材目录，独立指定图层 | 全局唯一，区分大小写，可用中文、数字。文件名含空格时加双引号 |
| `load cover <id> <filename>` | `Data/Image/Cover/` | 预加载道具/插图遮罩（`.png` / `.jpg`） |
| `load spr <id> <spr_asset> [scale=<倍率>] [idle=<动画名>]` | `Data/Spr/` | 预加载 Spine 立绘（通常省略 `.skel`，例外见下文），默认材质 |
| `load sprC <id> <spr_asset> [scale=<倍率>] [idle=<动画名>]` | `Data/Spr/` | 预加载 Spine 立绘并直接启用 `signal` 全息扫描线材质 |
| `load custom <id> <scale> <idle_anim> <spr_name> [<img1.png>,...]` | `Data/Spr/` | 旧版自定义 Spine 立绘。贴图列表必填，自动选择待机可写 `""` |
| `load customC <id> <scale> <idle_anim> <spr_name> [<img1.png>,...]` | `Data/Spr/` | 同 `load custom`，启用 `signal` 全息扫描线材质 |
| `load char <id> <scale> <folder> [<img1.png>,<img2.png>,...]` | `Data/Character/<folder>/` | 加载自定义静态多差分立绘。已加载的 `03.png` 可用 `spr state <id> 03.png` 或 `spr state <id> 03` 切换，对白表情同样支持两种写法 |
| `load charC <id> <scale> <folder> [<img1.png>,<img2.png>,...]` | `Data/Character/<folder>/` | 同 `load char`，启用 `signal` 全息扫描线材质 |
| `load bgm <id> <filename>` | `Data/Bgm/` | 预加载背景音乐（`.ogg` / `.wav` / `.mp3`） |
| `load amb <id> <filename>` | `Data/Ambience/`（回退 `SoundEffect/`、`Bgm/`） | 预加载独立循环环境音轨（不受 `se stop` 影响） |
| `load se <id> <filename>` | `Data/SoundEffect/` | 预加载音效（`.wav` / `.ogg` / `.mp3`） |
| `load voice <id> <rel_path>` | `Data/Voice/<folder>/` | 预加载角色语音（支持子目录相对路径，如 `JP_Aris/Aris_Lobby_1.ogg`） |
| `load l2d <id> <Asset_home> [scale] [anim] [bgm=<file>]` | `Data/L2D/` | 预加载记忆大厅 L2D（自动关联同名前缀 `*_timeline.json`） |
| `load spinebg <id> <Asset> [scale] [anim]` | `Data/L2D/SpineBG/` | 预加载 Spine 动态背景 |
| `load video <id> <rel_path>` | `Data/Video/` | 预加载过场视频 |
| `char <id> "<名称>" "<社团>" [spr=<spr_asset>\|spr=none] [comm]` | `Data/Spr/` | 声明角色档案并自动预加载立绘；社团留空 `""` 时页面不显示社团栏；`spr=none` 表示无立绘纯画外音；带 `comm` 启用全息材质 |
| `load end` | — | 显式结束资源预加载区，进入正文演出 |

> **Spine 加载参数**　普通和全息立绘都可写成 `load spr alice OutfitA scale=0.85 idle=Idle_01` 的形式，全息时把 `spr` 改为 `sprC`。两个参数可单独使用，须写在明确的素材代号之后。倍率为有限正数，默认 1，仅缩放骨骼，不改变站位。待机动画名区分大小写，含空格时写作 `idle="Wait A"`。省略或未找到指定动画时依次查找 `Idle_01`、`00`、第一段动画。图集列出的每张贴图都要放齐。
>
> **旧稿与省参**　`load spr alice` 沿用同名素材。旧版忽略的尾参只有完整匹配以上具名格式时才生效。重复、残缺或混入其他尾参时不应用这组参数。旧 `custom` 与 `customC` 使用显式贴图列表，缺少列表时跳过该立绘。清单中的裸文件名先查骨骼所在目录，再查同一素材库的 Spr 根目录。带路径的文件名从该根目录查找。不可直接删掉原清单。静态 `load char alice 1 Face [02.png,01.png]` 以第一张为默认差分，`charC` 同理。旧稿省略清单时按原顺序查找立绘，若命中骨骼，静态倍率不生效。

> **Spine 立绘代号**　新导入时，一套素材放进 `Extra/Spr/<来源文件夹名>/`，同名目录已占用时拒绝覆盖。角色 ID、目录名、骨骼主名相互独立。单套用目录名，例如 `load spr alice OutfitA` 可指向 `Extra/Spr/OutfitA/Different.skel`。同目录多骨骼或同层平铺骨骼遮挡目录时，用 `目录名/骨骼主名`。保留旧平铺文件及查找顺序。仅当 `Data/Spr/` 平铺骨骼被 `Extra/Spr/` 同名目录遮挡且带后缀能准确定位时，编辑器可写出 `.skel`，例如 `load spr alice OutfitA.skel`。

> **导入自定义素材说明**：自定义角色（静态多差分 PNG 单独放入 `Extra/Spr/<目录>/`，用 `load char` 载入，可在 `Extra/custom_meta.json` 中设置纵向偏移，显式列出图片时也兼容 `Extra/Character/<目录>/`；Spine 4.2 的 `.skel`、`.atlas` 和 `.png` 贴图放入 `Extra/Spr/`，新稿用 `load spr` 或 `load sprC` 载入）、自定义背景/插图（`Extra/Image/Background/`、`Extra/Image/Cover/`，支持 `.jpg`、`.jpeg`、`.png`）、自定义音频（背景音乐 `Extra/Bgm/`、音效 `Extra/SoundEffect/`、语音 `Extra/Voice/`，支持 `.ogg`、`.wav`、`.mp3`）、自定义视频（`Extra/Video/`，编译器默认补全 `.mp4`）、自定义 L2D（`.skel`、`.atlas` 和 `.png` 贴图放入 `Extra/L2D/`，也可从 `Extra/Spr/` 加载）及自定义字体（`.otf`/`.ttf`/`.ttc` 放入 `Extra/Fonts/`，ZIP 导入与原包保留规则见下文「字体目录」）均可按上表载入，查找本地媒体时优先使用 `Extra/`，未显式指定 `Extra/` 且未找到匹配项时再查找 `Data/`。

### 1.2 显式加载与隐式加载规则

- 新建素材代号和角色 ID 使用 `[A-Za-z][A-Za-z0-9_]*`。直接引用代号，文件名和正文按需加引号。仅避开所在位置的冲突，例如角色 ID 不占用批量目标 `front`，音效可写 `load se stop "门铃 1.wav"` 和 `se play stop`。官方 BGM 编号照常使用。
- 完整写法示例有 `bg set room`、`bg crossfade room 0.5`、`cover set photo`、`bgm set daily`、`voice play greeting`、`amb play rain` 和 `spr hide aru`。旧稿保留简写读法。显式角色目标如 `s "My Room" hide`、`spr hide "My Room"` 在顺播与跳行中均表示一个角色。多个目标的简写仍以空格分隔。
- 旧数字背景在渐显时写 `bg reveal "123"`，延迟时同样加引号。插图 `move`、`pos` 和 `scale` 的数字首参即使加引号也按坐标或倍率解析，请给目标另取代号。`cover hide` 保留已加载数字 ID 优先。

- 推荐在文件头部统一用 `char` 声明全部出场角色，并用 `load` 显式声明背景、BGM、SE、Voice 与 L2D，确保剧本可读性与零歧义。
- `bg set <stem>`、`bgm set <stem>`、`se play <stem>`、`voice play <rel_path>`、`l2d show <Asset_home>` 支持预处理器自动查找并隐式预加载，但跨子目录语音或需要自定义短 ID 时仍应使用 `load`。

```text
// 1) 资源预加载与角色声明
load bg bg_club BG_CS_Millennium_01.jpg
load bgm bgm_daily Theme_04.ogg
load se se_door SE_DoorOpen_01.wav
load voice v_aris_01 JP_Aris/Aris_Lobby_1.ogg
char aris "爱丽丝" "游戏开发部" spr=aris_spr
char arona "阿罗娜" "什亭之匣" spr=arona_spr comm
char narrator_voice "神秘声音" "？？？" spr=none
load end

// 2) 节拍设置与正文演出
auto default
bg crossfade bg_club 0.5
bgm set bgm_daily
```

---

## 2. 舞台坐标系与 8 个官方标准槽位

ArisStudio 采用与 Blue Archive 2960×1440 NGUI（`Constraint.Fit` 16:9 有效视口 `2960×1665`）严格一致的坐标系换算：

- **参考设计宽度 / 16:9 高度**：`2960 px × 1665 px`（正交相机 `orthoSize = 10.0`，视口世界高度 `20.0`，16:9 视口世界宽度 `35.5556`）
- **像素换算比**：`1 px = 20 / 1665 ≈ 0.012012 world unit`
- **立绘枢轴高度**：`Y = 10.8`（世界坐标基准）
- **Z 轴深度与材质渲染队列（由远到近）**：
  - 立绘的 `Material.renderQueue` 按 `Q = 3090 + 前排偏移 + 本记录序号 + 1` 计算。前排偏移为 10，后排为 0，序号从 0 起算。
  - `BackSide_BG (10.0)` -> `L2D / SpineBG (5.0)` -> `FX_Background (2.5)` -> `Characters_BackRow (Z=0.0, Q 偏移 0)` -> `Characters_FrontRow (Z=0.0, Q 偏移 10)` -> `FX_Front (-2.0)` -> `FrontSide_UI (-5.0)` -> `Main_Camera (-10.0)`

### 2.1 官方 8 槽位参数表

舞台仅存在**前排 5 槽位 (`f1`–`f5`)** 与 **后排 3 槽位 (`b1`–`b3`)** 共 8 个官方标准槽位（亦兼容别名 `farleft`/`left`/`center`/`right`/`farright` 或 `fl`/`l`/`c`/`r`/`fr`）：

| 槽位 ID | 排位 | 世界 X | 1440p 像素 X | Y 偏移 | 缩放 | 默认 Z / Q 偏移 | 位置说明 |
| :--- | :--- | ---: | ---: | ---: | ---: | :--- | :--- |
| `f1` | Front | `-11.1111` | `-925 px` | `0.0000` (`0 px`) | `1.0x` | `0.0` / `+10` | 前排最左 |
| `f2` | Front | `-5.2252` | `-435 px` | `0.0000` (`0 px`) | `1.0x` | `0.0` / `+10` | 前排左 |
| `f3` | Front | `0.0000` | `0 px` | `0.0000` (`0 px`) | `1.0x` | `0.0` / `+10` | 前排居中 |
| `f4` | Front | `+5.2252` | `+435 px` | `0.0000` (`0 px`) | `1.0x` | `0.0` / `+10` | 前排右 |
| `f5` | Front | `+11.1111` | `+925 px` | `0.0000` (`0 px`) | `1.0x` | `0.0` / `+10` | 前排最右 |
| `b1` | Back | `-6.4264` | `-535 px` | `+2.2823` (`+190 px`) | `0.8x` | `0.0` / `+0` | 后排左（位于前排之后） |
| `b2` | Back | `0.0000` | `0 px` | `+2.2823` (`+190 px`) | `0.8x` | `0.0` / `+0` | 后排中（位于前排之后） |
| `b3` | Back | `+6.4264` | `+535 px` | `+2.2823` (`+190 px`) | `0.8x` | `0.0` / `+0` | 后排右（位于前排之后） |

### 2.2 舞台站位示意图

```text
  -11.11       -6.43   -5.23        0.00        +5.23   +6.43       +11.11  (World X)
+---------------------------------------------------------------------------+
|                                                                           |
|                [ b1 ]            [ b2 ]            [ b3 ]                 | <- Back Row:  0.8x, Y=+2.28 (+190px), Q offset +0
|                -535px             0px              +535px                 |    (位于前排之后，不受自动排位影响)
|                                                                           |
|   [ f1 ]              [ f2 ]     [ f3 ]     [ f4 ]              [ f5 ]    | <- Front Row: 1.0x, Y=0, Q offset +10
|   -925px              -435px      0px       +435px              +925px    |    (参与 spr layout 自动排位)
|                                                                           |
+---------------------------------------------------------------------------+
```

### 2.3 前排自动排位规则

- `spr layout [speed]`：对当前在场的**前排角色**执行一次横向排位。已定位者从左到右排列，未定位者排在末尾，同位置按登场顺序排列。省略 `speed` 或值不大于 0 时瞬时落位，正值时平移。**后排角色 (`b1`–`b3`) 始终保持原位不受影响**。
- `spr autolayout on|off [speed]`：默认关闭。开启时立即排位。单人 `show` / `showD` / `al` / `ar` 未指定位置时会重排，前排角色这样重新登场会释放原来的槽位。`hide` / `hideD` 和滑出 `dl` / `dr` 开始时会重排，倒地 Auto 在实际退场时才触发，Keep 不触发。显式指定登场位置时，该次登场不触发重排。关闭后仍可单独执行 `spr layout`。
- 瞬时排位会停住坐标移动中的基础高度，正速度排位保留原纵向运动。独立的 `moveY` 不受影响。有明确等待时，跳行会恢复排位开关、尚未触发的延迟和进行中的排位。滑入或滑出者仍按原跳行规则落稳，其他前排按实际进度恢复。
- 官方前排人数阵型映射：
  - **1 人**：`f3`
  - **2 人**：`f2`, `f4`
  - **3 人**：`f1`, `f3`, `f5`
  - **4 人**：`f1`, `f2`, `f4`, `f5`
  - **5 人**：`f1`, `f2`, `f3`, `f4`, `f5`。超过 5 人时在 `f1` 至 `f5` 之间等距排列。

---

## 3. 角色调度、官方 10 动作与视觉状态

新稿按 `spr <动作> <id> [参数]` 排列。指定槽位时用 `@` 连接角色 ID 和前排 f1–f5 或后排 b1–b3。例如 `spr show aru@f3`、`spr showD aru@b2`、`spr move aru@f2 0.6`。不指定站位写 `spr show aru`。坐标仍单独填写，如 `spr move aru 2.5 0.6s`。旧稿 `s aru showD f3` 和 `spr showD aru f3` 仍可播放。`spr show "My Room"@f3` 指定站位，引号内的 `"aru@f3"` 则是完整 ID。

**同拍操作多个目标。** 在标准写法的目标位置用 `+` 连接已声明的角色，不在加号两侧留空格。`spr show aru@f1+kei@f3` 逐人指定槽位，`spr showD aru+kei` 沿用各自位置。`spr move aru@f2+kei@f4 0.6` 共用时长，移动时不能一人写槽位、另一人省略槽位。`spr hl aru+kei 0.41 0.3`、`spr emo aru+kei Heart`、`spr state aru+kei 03`、`spr hideD aru+kei` 依次对两人执行同一操作。`at 1` 加在整条指令前，两人一起延迟 1 秒。全体、前排和后排单独使用，不能混入名单。

**旧稿兼容。** 本版开始，标准 `spr` 和 `pic` 操作中未加引号的 `A+B` 表示两个目标。若原来只有一个名为 `A+B` 的对象，写成 `"A+B"`。目标留空、重复、未声明或站位无效时整行不执行。旧稿 `show aru@f1 kei@f3` 仍可播放，可在当前草稿中主动转换。旧 `show aru 3`（未声明名为 `3` 的角色）和 `show aru@3` 的 3 是横坐标，槽位写 `@f3`。`left` 等英文位置词不指定槽位，请核对原意。

### 3.1 入场、退场、侧滑与位移

| 指令语法 | 时长 / 缓动 | 说明 |
| :--- | :--- | :--- |
| `spr show <id>[@slot]` | `0.7s` 平滑插值 | 角色材质 `_Color` 从黑色过渡到当前颜色。可选槽位 `f1`–`f5`、`b1`–`b3` |
| `spr showD <id>[@slot]` | `0.0s` | 瞬时显示角色 |
| `spr hide <id>` | `0.7s` 平滑插值 | 角色材质 `_Color` 过渡到近黑色，随后隐藏角色；记住退场前的落点、基础倍率与遮挡层级 `Z`。自动排位关闭且无新定位时，无参 `show/showD` 沿用原落点和倍率 |
| `spr hideD <id>` | `0.0s` | 立即隐藏，保留与 `hide` 相同的落点、倍率、特写和层级 `Z` |
| `spr hide all` / `spr hideD all` | `0.7s` / `0.0s` | 平滑变暗后隐藏或瞬时隐藏全部在场角色。分排也可写 `s hide front`、`s hideD back`。若已加载同名角色 `hide` 或 `hideD`，用目标在前的 `s front hide`、`s back hideD` 避免歧义 |
| `spr <action> all\|front\|back [args]` | 随子动作 | 批量对全部 / 前排 / 后排在场角色执行动作、表情、情绪、亮度（`hl <0..1> [秒]`）、滤镜或隐藏。批量筛选初始按来源槽位判定，新式槽位移动开始时改按目标排，`front` 仅作用于前排，`back` 仅作用于后排，另一排保持不变。未移槽的自由坐标角色按前排处理（兼容 `#all`/`all_front`/`all_back`） |
| `spr al <id>[@slot]` | `0.6s` EaseOutQuad | 从逻辑来源槽对应的右侧屏外起点向左滑入，如 `f3` 从 `X = 2331 px` 滑至 `0` |
| `spr ar <id>[@slot]` | `0.6s` EaseOutQuad | 从逻辑来源槽对应的左侧屏外起点向右滑入，如 `f1` 从 `X = -2500 px` 滑至 `-925 px` |
| `spr dl <id>` | `0.6s` EaseOutQuad | 从当前位置滑至左侧屏外并隐藏，八个槽位的终点均为 `X = -3000 px` |
| `spr dr <id>` | `0.6s` EaseOutQuad | 滑至逻辑来源槽对应的右侧屏外终点并隐藏，如 `f1` 为 `X = 3500 px`、`b2` 为 `3000 px` |
| `spr pos <id>@<slot>` 或 `spr pos <id> <x>` | `0.0s` | 瞬时将角色定位到官方槽位或世界 X 坐标（定位到槽位时按目标槽位应用缩放，`pos` 不保留原缩放）。已在场角色保留 `Q` 与来源槽位归属；移离来源槽位后，若其他角色随后进入该空出槽位，将仅转移槽位归属而不隐藏已移走角色（保持当前分组用于 `front`/`back` 批量隐藏） |
| `spr move <id>@<slot> [秒 [keep]]` | 默认 0.6 秒 | 0.4.2 起，裸非负数是耗时，0 立即到位。起步即按目标排筛选，X 和基础高度一起变化，基础倍率随高度变到前排 1 或后排 0.8。末尾小写 `keep` 保持原大小，须先填耗时。保留来源槽位与渲染队列 Q。例如 `spr move aru@b2 0.6 keep`。 |
| `spr move <id>@<slot> <秒>s` 或 `spr move <id> <slot\|x> [速度\|<秒>s]` | 旧式 | 带 s 的旧式移槽保留原分组和倍率。槽位分开写、角色在前及世界 X 的裸数字仍是速度。旧稿 `spr move aru@f2 25` 现在耗时 25 秒，若原意是速度 25，写 `spr move aru f2 25`。 |
| `spr moveX <id> <x> [秒或 speed 值]` | 默认 0.6 秒 | 只接手世界 X，基础 Y 和局部升降继续。正速度按横向距离计算，至少 0.05 秒。兼容 `spr movex <id>@<slot>`，具名槽位按旧规则一起移动 X 和基础 Y，保留原排与倍率，裸数字仍是速度。 |
| `spr moveY <id> <y> [秒或 speed 值]` | 默认 0.6 秒 | 移到相对基础高度的局部 Y，正数向上。指定正速度时匀速，指定耗时或省参时二次缓出。 |
| `spr offset <id> <dx> <dy> [秒]` | 默认 0 秒 | 执行时取当前世界 X 和基础 Y 加增量，右上为正，保留局部升降、倍率与 Z。时长用不带 s 的非负秒数。 |
| `spr moveXY <id> <x> <base_y> [秒或 speed 值]` | 默认 0.6 秒 | 按直线二次缓出，世界 X 向右、基础 Y 向上为正。保留原排、倍率、层级和渲染队列。正速度按二维距离计算，至少 0.05 秒。与局部升降独立叠加。例如 `spr moveXY a 2.25 1.5 0.6`。 |
| `spr y <id> <world_y>` | `0.0s` | 瞬时设置局部 Y 偏移 |
| `spr z <id> <depth>` / `spr z <id> reset` | `0.0s` | 瞬时设置绝对遮挡层级（支持正负与小数，数值越大越靠前，`reset` 恢复默认 0。角色与独立图片、前景插图共用 Z。普通 `hide` 与瞬隐 `hideD` 均保留）。跳到明确等待之后，延迟设值和复位按顺播顺序执行，未到时继续等待。 |
| `spr scale <id> <倍率> [秒]` | 默认 `0s` | 自定义倍率可为负数，绝对值 1 为原大小，负数同时翻转 X/Y，0 不可见但仍在场。乘以基础倍率和特写倍率。0 秒立即生效，正数从当前值二次缓出，重复设置从当前值接续，不阻塞 |
| `spr close <id> [0]` / `spr closeD <id>` | `0.0s` | 特写瞬时放大至当前基础倍率与自定义倍率乘积的 **`1.4` 倍**，同时下移 **`195 px`**（官方坐标） |
| `spr back <id> [0]` / `spr backD <id>` | `0.0s` | 瞬时恢复原槽位倍率及位置 |

**三轴移动计时（0.4.2）**　操作在前且目标是数值坐标时，`spr moveX`、`spr moveY`、`spr moveXY` 的非负裸数字按秒执行，0 立即到位。`spr moveX a 5 25` 现在耗时 25 秒，若原意为速度 25，请写 `spr moveX a 5 speed 25`。显式速度为 0 或负数时，三种移动均采用 0.6 秒。仍接受带 s 的非负耗时。

角色在前的旧稿（如 `s a moveY 2 0`、`a moveX 5 25`）仍把裸数字当作速度。裸负数也保留旧速度含义。旧纵移非正速度立即到位，旧横移、双轴非正速度用 0.6 秒。旧纵移速度 0 改写为 `spr moveY a 2 0` 才保持立即到位。`move`、具名 `moveX`、`offset` 和图片移动另按各自规则执行。

**角色交错移动（0.4.2）。** 具名槽位移动默认或指定耗时时，前段基础移动还在进行就改去另一槽，会先到上一目标再折返。旧式正速度仍从当前位置开始。数值横移只接手当前 X，基础 Y 继续原运动。双轴坐标移动从执行时的 X 和基础 Y 出发，局部升降独立。直接定位 `x` 仍会取消基础移动。

`spr offset` 只在增量非零的轴上从当前位置累加，另一轴保持原终点和剩余时间。例如 `spr moveXY aris 6 2 1s` 后等待 0.3 秒，再执行 `spr offset aris 0 2 0.4`，角色继续向 X=6 移动，同时从当前基础高度上升 2。两轴增量都为 0 时不打断移动。旧稿如依赖数值改向先跳到上一终点、零增量停轴，需重新核对。图片、背景与前景插图不适用此规则。

同一具名槽位只能有一个活动角色。未移离原槽位时换人会停用原角色，同拍先激活新角色，再执行动作和气泡；若原角色已通过 `offset`/`move`/`movex`/`movexy`/`pos`/`x` 移离其来源槽位（或世界 X 或基础 Y 与来源槽位对应坐标的差值 `> 0.01`），其他角色随后进入该空出槽位时仅转移槽位归属，不会隐式隐藏已移走角色，且保留其当前的前/后排分组（移回来源槽位则恢复同槽替换规则）。

关闭自动排位且没有新定位时，`hide`、`hideD` 后无参 `show/showD` 沿用退场落点和基础倍率。`dl/dr` 滑出和倒地 Auto 隐藏后记住动作开始时的实际位置和基础倍率。比如从 `f3` 经 `pos b2` 重登用后排倍率 `0.8`，经旧式 `move b2` 或新式 `spr move a@b2 0 keep` 则保留 `1`。以上退场均保留自定义倍率、特写和 Z，缩放渐变继续计时。重复隐藏不复位。显式定位优先，无参 `ar/al` 有有效来源槽时仍按来源槽位置和倍率滑入。

滑动坐标使用官方像素，以画面中心为 `X = 0`。`ar/al/dr/dl` 优先按逻辑来源槽查询端点；无绑定时左、右屏外坐标直接取 `-3000 px`、`3000 px`。

### 3.2 官方 10 角色动作

| 官方动作名 | 指令语法 | 对应官方 Clip | 时长 | 自动隐藏 | 演出效果 |
| :--- | :--- | :--- | ---: | :--- | :--- |
| `Idle` | `spr empty <id>` | `Empty` | `0.000s` | 否 | 重置当前程序动作姿态，恢复自然待机 |
| `Shake` | `spr shake <id>` | `UIAni_SC_Char_Shake_2` | `0.483s` | 否 | 受击/震惊水平衰减大震（`0 -> -40 -> +40 -> -10 -> +10 -> -5 -> +5 -> 0 px`） |
| `Greeting` | `spr greeting <id>` | `UIAni_SC_Char_Greeting` | `0.717s` | 否 | 礼貌鞠躬/点头（`Y: 0 -> -100 px -> 0`，微压缩 `scale.y 0.99`） |
| `FalldownLeft` | `spr falldownL <id>` / `falldownLeft` | `UIAni_SC_Char_FallDownL` | `1.783s` | 否 | 向左摇晃倾倒（最大 `-41.7°`），`0.867s` 后坠出屏外（`Y=-2388 px`），保持末姿并保留在场 |
| `FalldownRight` | `spr falldownR <id>` / `falldownRight` | `UIAni_SC_Char_FallDownR` | `1.783s` | 否 | 向右摇晃倾倒（最大 `+41.7°`），`0.867s` 后坠出屏外（`Y=-2388 px`），保持末姿并保留在场 |
| `FalldownLeftKeep` | `spr falldownLKeep <id>` | `UIAni_SC_Char_FallDownL` | `1.783s` | 否 | 向左倒地后保持末姿并保留在场（需手动 `hide` 或复位） |
| `FalldownRightKeep` | `spr falldownRKeep <id>` | `UIAni_SC_Char_FallDownR` | `1.783s` | 否 | 向右倒地后保持末姿并保留在场（需手动 `hide` 或复位） |
| `Stiff` | `spr stiff <id>` | `UIAni_SC_Char_Shake_1` | `0.783s` | 否 | 紧张/害怕高频微颤（`X ±7 px` 快速抖动） |
| `Hophop` | `spr hophop <id>` | `UIAni_SC_Char_Flipping` | `0.650s` | 否 | 愉悦连续双跳（连续两次 `+64 px` 弹跳） |
| `Jump` | `spr jump <id>` | `UIAni_SC_Char_Jump` | `0.333s` | 否 | 干脆单次轻跳（`Y: 0 -> 58.72 -> 64 -> 10 -> 0 px`） |

普通倒地与 `Keep` 等效。显式 `falldownLAuto`、`falldownRAuto`、`falldownLeftAuto`、`falldownRightAuto` 或 `falldownL auto` / `falldownR auto` 在 Animator 退出时（约第 92 帧，`1.5333s`）隐藏，重登规则同滑出。

从指定行开始时，能由显式 `wait` 确定经过时间的倒地会从对应姿势继续。退出前用 `idle`、`empty` 或其他身体动作打断倒地，会取消该次自动退场。退场后单独复位不会使角色重新登场。

> 提示：冒号对话修饰符 `<id>(shake): "..."` 与独立指令 `spr shake <id>` 均直接触发 `0.483s` 官方受击大震 `UIAni_SC_Char_Shake_2`。

**独立随机震动（AS 扩展）**　`spr shakeRandom <id> <强度> [秒=0.5] [频率=6]`，例如 `spr shakeRandom aris 20 0.5 6`。也可用 `spr shakeRandom aris 20` 或已声明角色的简写。不能放进对白动作。原有 `shake`、`stiff` 与对白 `(shake)` 保持官方动作。原有角色单轴 `shakeX`、`shakeY` 仍按频率、幅度、半周期数读取。

角色随机和独立图片震动使用 1920×1080 舞台单位。强度必填，积木预填 20。强度和时长非负，任一为 0 时立即停止该方向。频率为正整数，正时长分为 `max(2, trunc(频率 × 秒数))` 段，各段用时按 1、2、3…递增，强度逐段减弱，末段归位。频率 9、2 秒分为 18 段。随机方向按 ID 可复播。三种偏移互相叠加，可与移动同时执行，不阻塞。重发只替换同种偏移，隐藏全部停止，重显不残留。不会改变 Z 或移动终点。

### 3.3 角色表情与视觉状态

| 状态/属性 | 指令语法 | 免疫发言变暗 | 说明 |
| :--- | :--- | :--- | :--- |
| Spine 动画 | `spr spine <id> <动画原名> [loop\|once] [track=N]` | 循环、轨道 1 | 仅限已加载的 Spine 立绘，精确区分 `01` 与 `010`。同轨替换，其他轨继续。单次保持结束姿态，两种方式都不阻塞。 |
| 恢复指定轨道 | `spr trackclear <id> track=N` | — | 解除指定轨的自定义动画。轨道 0 恢复加载时指定的待机，1 恢复上次普通表情，2 释放眨眼轨道，3 及以上清除叠加。 |
| 恢复全部 | `spr trackclear <id> all` | — | 清除该角色的全部自定义轨道。显式切换普通表情也会清除全部并改用新表情，未指定表情的对白保留轨道。自定义动画占用 1 或 2 时暂停自动眨眼。 |
| 表情切换 | `spr state <id> <expr>` | — | 切换 Spine 表情编号（如 `00`、`01`、`02`...`99`）；切换前自动重置插槽至 SetupPose 防止残留，默认态与以 `01` 结尾的表情会自动眨眼 |
| 全息通讯 | `spr signal <id> [on\|off]` | 否 | 全息扫描线（默认 `on`，`_GlitchFreq = 0.95`），非发言时压暗至 `0.41` |
| 黑色剪影 | `spr silhouette <id> [on\|off]` | 是 | 纯黑剪影填充（独立位标志，与 `white` 互不互斥，可独立开关） |
| 白色剪影 | `spr white <id> [on\|off]` | 否 | 白色剪影（独立位标志，与 `silhouette` 互不互斥），非发言时压暗至 `0.41`，支持淡入淡出 |
| 色差故障 | `spr glitch <id> [on\|off]` | 否 | 官方 20-tap RGB 色差撕裂故障特效 |
| 单角色滤镜 | `spr filter <id> gray\|sepia\|none [amount]` | 否 | 仅对单个角色立绘施加灰阶或暖棕滤镜（`amount` 范围 `0..1`，默认 `1.0`；传 `none` 或 `0` 清除） |
| 不透明度 | `spr alpha <id\|all\|front\|back> <0..1> [秒=0]` | — | 默认 1，0 完全透明但仍占槽。可写 `spr alpha aru+kei 0.6 0.8`。从当前值二次缓出，不阻塞。高亮与气泡独立，退场再登场保留设置 |
| 高亮亮度 | `s <id\|all\|front\|back> hl <0..1> [秒]` | — | 0 为黑，0.41 为压暗（编辑预设），1 为高亮。省略或填 0 秒立即生效，正数按二次缓出从当前亮度变化，不阻塞。绑定立绘的冒号对白和 `th` 自动接管亮度，旁白和普通 `t/tc` 不打断 |
| Spine 皮肤 | `spr skin <id> <skin_name>` | — | 切换立绘 Spine Skin（需先在 `characters_and_spr_index.json` 中确认支持） |

---

## 4. 官方 20 情绪气泡

触发方式：独立指令 `spr emo <id> <EmoticonName>`，或写在冒号对话修饰符内 `<id>(<expr>, <EmoticonName>): "..."`。全部 20 个官方情绪气泡均已绑定 **20/20 独立官方音效**（兼容旧脚本别名 `Action`→`Respond`、`Anxiety`→`Upset`、`Idea`→`Dot`）。

气泡从触发时开始计时，等待和对白期间继续播放，到时自行消失。同一角色再次触发气泡会替换上一枚，其他角色的气泡独立计时。

| 情绪名 | 时长 | 自动配套 SFX | 音量倍率 | 适用语境 |
| :--- | ---: | :--- | ---: | :--- |
| `Heart` | `1.300s` | `SFX_Emoticon_Motion_Heart` | `1.00` | 喜爱、心动、愉悦 |
| `Respond` | `1.117s` | `SFX_Emoticon_Motion_Respond` | `1.00` | 三线爆发、回应、察觉 |
| `Music` | `1.383s` | `SFX_Emoticon_Motion_Music` | `1.00` | 哼歌、轻快、俏皮 |
| `Twinkle` | `2.500s` | `SFX_Emoticon_Motion_Twinkle` | `1.00` | 闪亮、得意、满怀期待 |
| `Upset` | `1.767s` | `SFX_Emoticon_Motion_Upset` | `1.00` | 慌乱、焦虑、漩涡烦躁 |
| `Sweat` | `1.283s` | `SFX_Emoticon_Motion_Sweat` | `1.00` | 尴尬、冷汗、苦笑 |
| `Dot` | `1.683s` | `SFX_Emoticon_Motion_Dot` | `1.00` | 无语、沉默省略号 `...` |
| `Chat` | `1.283s` | `SFX_Emoticon_Motion_Chat` | `1.00` | 健谈、热络交谈 |
| `Exclaim` | `1.483s` | `SFX_Emoticon_Motion_Exclaim` | `1.00` | 警觉、顿悟、感叹 `!` |
| `Surprise` | `1.317s` | `SFX_Emoticon_Motion_Surprise` | `1.00` | 震惊、大吃一惊 `!?` |
| `Question` | `1.483s` | `SFX_Emoticon_Motion_Question` | `1.00` | 疑惑、好奇 `?` |
| `Shy` | `1.250s` | `SFX_Emoticon_Motion_Shy` | `1.00` | 害羞、脸红、腼腆 |
| `Angry` | `1.033s` | `SFX_Emoticon_Motion_Angry` | `0.65` | 生气、恼怒、青筋 |
| `Steam` | `1.083s` | `SFX_Emoticon_Motion_Steam` | `1.00` | 气炸、怒气喷发蒸汽 |
| `Sigh` | `1.083s` | `SFX_Emoticon_Motion_Sigh` | `1.00` | 叹气、无奈、松一口气 |
| `Sad` | `1.667s` | `SFX_Emoticon_Motion_Sad` | `1.00` | 失落、消沉黑线 |
| `Bulb` | `1.667s` | `SFX_Emoticon_Motion_Bulb` | `1.00` | 灵光一闪、想到主意 |
| `Tear` | `1.200s` | `SFX_Emoticon_Motion_Tear` | `1.00` | 落泪、含泪、委屈哭泣 |
| `Think` | `1.300s` | `SFX_Emoticon_Motion_Think` | `1.00` | 思索、思考气泡 |
| `Zzz` | `2.833s` | `SFX_Emoticon_Motion_Zzz` | `1.00` | 犯困、熟睡 |

---

## 5. 背景、插图遮罩、幕布、镜头与滤镜

### 5.1 背景控制 (`bg`)

| 指令语法 | 默认时长 / 缓动 | 说明 |
| :--- | :--- | :--- |
| `bg set <id> [sec]` | `0.0s` | 省略时长或填 `0` 立即切换，恢复不透明原色。正数指定交叉淡入的秒数 |
| `bg crossfade <id> [sec=0.5]` / `bg fade <id> [sec=0.5]` | `0.5s` Linear | 留空时默认使用 0.5 秒。填 0 会立即切换，填正数可指定交叉淡入的时长。 |
| `bg reveal <id>` | `0.5s` Linear | 渐显新图。旧图立即消失，新图从透明逐渐显示，时长固定。数字素材名加引号，例如 `bg reveal "123"` |
| `bg change <id>` | 即时 | 仅替换图片，保留当前颜色和透明度。已隐藏的背景仍然隐藏。若正在执行 `bg show`、`bg hide` 或 `bg reveal`，换图时停止原淡变 |
| `bg hl <值> [秒=0]` | 非阻塞 | 当前静态背景亮度，0 变黑，1 原色（默认），线性渐变 |
| `bg alpha <值> [秒=0]` | 非阻塞 | 静态背景不透明度 0～1。0 完全透明，0.5 半透明，1 完全不透明。时长非负，0 立即生效，正值从当前值线性渐变 |
| `bg show` / `bg showD` | `0.5s` / `0.0s` | 淡入或瞬时显示当前背景 |
| `bg hide` / `bg hideD` | `0.5s` / `0.0s` | 淡出至黑或瞬时隐藏当前背景 |
| `bg scale <scale> [sec=1.0]` | `1.0s` Linear | 线性缩放静态或动态背景，保留偏移。倍率 1 为原大小，0 缩到不可见且保留对象，可再放大。负数同时翻转 X/Y，非零绝对值不足 0.01 按 0.01 显示并保留方向。时长 0 立即生效 |
| `bg scroll <x> <y> [sec=1.0]` / `bg scroll <fromX> <fromY> <toX> <toY> [sec=1.0]` | `1.0s` Linear | 按 1920×1080 等比 Fit 线性滚动背景偏移。四参格式先跳到起点，再在时长内滚动到终点。 |
| `bg offset <dx> <dy> [sec=0]` | `0s` | 从当前背景偏移继续移动相对增量 |
| `bg reset [sec=1.0]` | `1.0s` Linear | 线性复位背景缩放、偏移与背景 ZMC（保留作者 `cam`） |
| `bg shakeX <freq> <amp> <halfCycles>` | 官方 `0.6s` | 水平衰减震动（8 关键帧 Hermite）；传 `0 0 0` 为官方标准 `0.6s / 100px@1440p`，否则时长 = `halfCycles / freq` |
| `bg shakeY <freq> <amp> <halfCycles>` | 官方 `0.6s` | 垂直衰减震动（规则同 `shakeX`） |

例如，`bg hide` → `wait 0.25` → `bg change B` 会在淡出约一半时换成 B，此后 B 保持该透明度。跳行和热预览按显式 `wait` 的秒数恢复换图进度。指定行导出按输出帧率对每段等待分别取到达指定时长的首帧。若中间需要点击或选择而无法推算停留时间，按淡变完成处理。

静态背景的 `crossfade` 与 `fade` 同义。KeiEditor 新建或主动编辑（含仅换素材）时，瞬切写 `bg set room`，交叉淡入写 `bg crossfade room 0.5`。旧 `fade`、正时长 `set` 按交叉淡入编辑，显式交叉淡入时长 0 仍写 0。未改动行保留原写法。渐显使用 `reveal`，不附时长。

图片亮度和不透明度均为 0～1，默认 1。亮度不改变透明区域。不透明度乘以显隐系数，0 仍保留图层。手写可省时长，默认 0 秒，生成写齐。不同属性可同时渐变，同属性从当前值接续。对隐藏的背景或插图操作不会使其出现。背景交叉淡入中调整属性先切到新图。`bg change` 保留换图瞬间的属性，`set`、`crossfade` 和 `reveal` 的新图恢复默认。同 ID 插图重显保留两项，换图或 `cover clear` 复位。重新加载或切换剧本后所有作者属性复位。

**0.4.2 更新说明。** `bg hl 0.5` 和 `bg alpha 0.5` 现在调整当前背景，KE 将两义均合法的短写列入待核对。值超过 1 会报错，不切换同名背景。要换图请写 `bg set hl 0.5` 或 `bg set alpha 0.5`。`bg hl`、`cover hl 0.5` 及对应的 alpha 写法仍按同名素材处理。旧播放器可能把 `bg hl 0.5 2`、`cover hl A 0.5 2` 当换图，新版按亮度执行，写齐参数不提示。`pic hl 0.5 1` 按图片 0.5 的亮度执行，若指名为 pic 的角色请写 `spr hl pic 0.5 1`。

兼容旧稿，`bg reveal` 和 `bg reveal 0.5` 仍按名为 `reveal` 的背景简写处理。`bg reveal A` 只接收一个素材名。要在渐显完成后再出标题，紧接 `wait 0.5`。KeiEditor 的「背景淡出后淡入」模板依次生成 `bg hide` → `wait 1` → `bg reveal <id>`。等待从淡出开始计时，满 1 秒时换图。

### 5.2 插图与道具遮罩 (`cover`)

用于展示信件、手机画面、CG 道具浮窗等前景图片层（由 `load cover <id> <filename>` 预加载）：

| 指令语法 | 默认时长 | 说明 |
| :--- | ---: | :--- |
| `cover set <id> [sec=0]` | `0s` | 省略时长或写 0 立即显示。对已显示且未在淡出的同名同图主图保留位置与倍率。正秒数重新淡入并缩放 |
| `cover hl <id> <值> [秒=0]` | 非阻塞 | 指定主图或叠加图的亮度，0～1，默认 1，线性渐变 |
| `cover alpha <id> <值> [秒=0]` | 非阻塞 | 仅调整指定主图或叠加图的不透明度。范围 0～1，时长非负。省略时长或填 0 立即生效，正值线性渐变 |
| `cover setD <id>` | `0.00s` | 瞬时显示主 Cover 图 |
| `cover add <id> [x=0] [y=0] [scale=1.0] [sec=0.22]` / `cover addD <id>` | `0.22s` / `0.00s` | 叠加或瞬时叠加显示额外 Cover 图层 |
| `cover show [id [sec=0]]` / `cover showD [id]` | `0s` | 无 ID 时恢复主图。指定 ID 时替换主图，`show` 可指定秒数淡入。省略时长的 `set/show` 对已显示且未淡出的同名同图去重，保留位置与缩放 |
| `cover move [id] <x> <y> [sec=0.35]` | `0.35s` | 平滑移动指定（或主）Cover 位置 |
| `cover offset [id] <dx> <dy> [sec=0]` | `0s` | 从当前 Cover 位置继续移动相对增量 |
| `cover pos [id] <x> <y>` | `0.00s` | 瞬时设置 Cover 位置 |
| `cover scale [id] <scale> [sec=0.25]` | `0.25s` | 平滑缩放主图或指定插图，保留位置。倍率 1 为原大小，0 缩到不可见且保留对象，可再放大。负数同时翻转 X/Y，非零绝对值不足 0.01 按 0.01 显示并保留方向。时长 0 立即生效。省略 ID 时作用于主图，指定插图请使用非数字别名，数字会被解释为倍率 |
| `cover hide [id] [sec=0]` / `cover hideD [id]` | `0s` | 默认瞬隐。可写 `cover hide 0.5` 淡出主图，已加载的同名数字 ID 优先。指定 ID 时隐藏匹配图层 |
| `cover clear` | `0.00s` | 立即清除全部 Cover 图层 |

TXT 和重新编译的 ASB 中，完整写法 `cover set A 0` 与 `cover set A` 等价。时长须为未加引号的零值。旧 ASB 保留编译时的播放结果。简写 `cover A 0` 和 `cover show A 0` 仍会复位。换图、淡出中及隐藏后重显不适用同图保留规则。需要复位时，依次写 `cover pos 0 0` 和 `cover scale 1 0`。正在淡入时，等淡入完成再设置倍率。

> 说明：Cover 默认尺寸与中心偏移对齐官方 `UIScenarioPopup` + `MakePixelPerfect()`（贴图宽高奇数补偶，按 2960×1440 Fit 缩放、倍率 `1.0`、默认中心 `Y=+174` NGUI 单位，无上限钳制）；`cover add/pos/move` 的作者显式 `(x, y)` 偏移以默认中心为原点，采用 1920×1080 舞台逻辑单位。

#### 独立图片（`pic`）

`bg` 用于换景，`cover` 管理原有主插图与附图。`pic` 用于自由摆放静态图片。每张图需在 `load end` 前声明，初始隐藏。同层按声明顺序叠加，后声明的在上。重显不置顶，换背景或 `cover clear` 不清除独立图片。`pic hide A+B` 同拍淡出两张已声明的图片，`pic hide "A+B"` 只淡出同名的一张。位置、时长或操作不同时，分别编辑每张图。

```text
load pic A cover "纸条 1.png" layer=mg
load pic B bg "窗户.png" layer=mg
load end
pic showD A [-450,0]
pic show B 0.5
wait 1
pic hideD B
pic move A 0 120 0.5
```

图层预设 `layer=bg`、`layer=mg`、`layer=fg` 分别对应 Z 为 −10、10、20。也可用 `z=10.5` 等有限数值指定初始 Z。角色默认 Z 为 0，前景插图主图与附图固定为 15。Z 越大越靠前。同 Z 时从前到后依次为前景插图组、独立图片、角色。图片按声明先后排序，角色沿用队列及首次登场顺序。对白和菜单独立显示。

场景滤镜始终作用于角色。独立图片仅在初始 Z 小于 0 时参与，之后改变 Z 只调整遮挡。仅背景滤镜和镜头不会改变独立图片。旧稿中较大的角色 Z 现在可以遮住图片和插图。`pic z show 1` 表示把图片 show 设为 1。若原意为淡入名为 z 的图片，请写 `pic show z 1` 或保留带引号的 `pic "z" show 1`。

逻辑画布 1920×1080 等比适配，原图像素乘倍率，锚点在图片中心。舞台中心为 (0,0)，向右和向上为正。显隐、位置、倍率与不透明度可并行调整，调整同一属性时从当前值接续。渐变不阻塞后续指令，先快后慢（OutQuad）。时长为非负秒数，0 立即完成。

| 写法 | 效果 |
| --- | --- |
| `pic showD <ID>` 或 `pic show <ID> [秒]` | 立即显示或淡入（默认 0.5 秒）。可紧跟目标写一对坐标，例如 `pic show A [-300,120] 0.5`。省略位置沿用原落点，首次在中心 |
| `pic hideD <ID>` 或 `pic hide <ID> [秒]` | 立即隐藏或淡出（默认 0.5 秒），保留位置、倍率和不透明度。隐藏期间仍能调整 |
| `pic z <ID> <数值>` / `pic z <ID> reset` | 立即改变遮挡，保留显隐。0 固定为 0，reset 恢复加载时的初始 Z。多个 ID 分别复位 |
| `pic move <ID> X Y [秒]` | 移动到绝对坐标，默认 0.5 秒 |
| `pic offset <ID> dX dY [秒]` | 从执行时的当前位置继续移动相对增量，默认立即 |
| `pic shakeX <ID> 强度 [秒] [频率]` | 左右震动，仅此 ID。例 `pic shakeX A 32 2 9` |
| `pic shakeY <ID> 强度 [秒] [频率]` | 上下震动，省略时长和频率时为 0.5 秒、6 |
| `pic shakeRandom <ID> 强度 [秒] [频率]` | 随机震动。三个操作均按 §3.2 的扩展规则执行 |
| `pic scale <ID> 倍率 [秒]` | 可为负数，绝对值 1 为原大小，负数同时翻转 X/Y。0 不可见且可恢复。默认 0.5 秒 |
| `pic hl <ID> 亮度 [秒]` | 0～1，初始 1，默认 0 秒。亮度与显隐、不透明度独立，隐藏再显示时保留 |
| `pic alpha <ID> 不透明度 [秒]` | 0～1，初始 1，默认 0 秒。与显隐系数相乘，重显不重置 |

**0.4.2 兼容变化。** 完整的新写法优先，目标缺失时也不改用旧解。`pic show hide` 显示图片 hide，要隐藏图片 show 写 `pic hide show`。`pic move scale 1.2 0.5` 移动图片 scale。`pic showD f3` 显示图片 f3，角色 pic 的登场请写 `spr showD pic@f3`。新写法不完整时仍可识别旧稿，例如 `pic move showD` 显示图片 move。旧稿 `pic "show" hide` 仍隐藏图片 show。角色 pic 与图片 state 同时存在时，`pic state hide` 有歧义，请分别用 `spr state pic hide` 或 `pic hide state`。普通打开旧稿保留原文。

### 5.3 全屏幕布 (`curtain`)

默认线性渐隐（`1.0s`）：

- 显隐：`curtain show [sec=1.0]`、`curtain hide [sec=1.0]`、`curtain showD`、`curtain hideD`
- 颜色与透明度：`curtain black`、`curtain white`、`curtain red`、`curtain color <#RRGGBB>`、`curtain a <0..1>`

### 5.4 镜头控制 (`cam`)

`cam` 控制全舞台。官方 `#zmc` 等五锚点指令只变换背景层，世界空间立绘不随动。空格语法使用秒，分号语法一律使用毫秒，含 `reset`。例如 `#zmc;move;0,0;1480;20` 用时 `0.020s`。默认时长 `1.0s`、默认线性插值（可选 `smooth` 平滑缓动）：

| 指令语法 | 参数范围 | 说明 |
| :--- | :--- | :--- |
| `cam zoom <scale> [sec=1.0] [linear\|smooth]` | `scale: 0.25..5.0` | 主镜头与背景同步推拉缩放 |
| `cam move <x> <y> [sec=1.0] [linear\|smooth]` | 世界坐标偏移 | 镜头平移 |
| `cam shake <强度倍率> [秒=0.6]` | 1 为原强度，0 停止。耗时 0 按 0.6 秒播放 | 镜头带动背景和角色一起左右晃动，沿用官方背景震动的 8 个关键帧。1 倍振幅基准为 100 个官方逻辑单位，随镜头缩放。只震背景用 `bg shakeX 0 0 0` |
| `cam shake official [强度倍率=1] [秒=0.6]` | 兼容旧稿，保留省参 | 和上行共用横向衰减曲线。自 0.4.2 起，不带 official 的旧数字写法也按倍率播放，原随机方向、幅度和省略耗时的效果会改变 |
| `zmc\|zmlt\|zmlb\|zmrt\|zmrb [move\|smooth\|instant] <posX> <posY> [sizeX=3160] [sec=1.0]` | 官方 1440p 像素（`3160 × 2220` 设计空间） | 官方 5 锚点推拉平移（居中/左上/左下/右上/右下，`zoom = 3160 / sizeX`，默认 `Linear` 线性推拉，传 `smooth` 切换 `EaseOutQuad`；支持 `zmc reset [sec=0.5] [smooth]` 及官方分号语法 `#zmc;move;posX,posY;sizeX;ms`；不含 ZMC 的多行 `beat:` 及转场黑幕遮盖期会自动复位背景 ZMC，独立的单行 author ZMC 与 `cam` 保持不变） |
| `cam reset [sec=1.0] [linear\|smooth]` | — | 复位镜头缩放至 `1.0`、偏移至 `(0, 0)`，并同步复位背景变换与背景 ZMC |

### 5.5 全屏滤镜 (`filter`) 与仅背景滤镜 (`filter bg`)

所有常驻滤镜**默认时长均为 `0s`（瞬时生效）**；当传入正数时长时采用 `SmoothStep` 过渡。

| 滤镜范围 | 指令语法 | 官方默认强度 | 默认时长 | 说明 |
| :--- | :--- | ---: | ---: | :--- |
| 全屏 | `filter red [intensity] [sec]` | `0.886` (`#FF0000 @ 226/255`) | `0.00s` | 全屏猩红警戒色调 |
| 全屏 | `filter gray [intensity] [sec]` | `0.900` | `0.00s` | 全屏去饱和灰阶 |
| 全屏 | `filter sepia [intensity] [sec]` | `1.000` | `0.00s` | 全屏暖棕回忆滤镜 |
| 全屏 | `filter blur [intensity] [sec]` | `1.000` | `0.00s` | 全屏 Dual Kawase 4-pass 模糊 |
| 全屏 | `filter wave [intensity\|off]` | `1.0` | `0.00s` | 水波扭曲。使用官方特效包 `UI_FX_BG_Wave_F`，无包时着色器默认强度为 `0.7` |
| 全屏 | `filter waveshort [intensity] [sec]` | `1.0` | 着色器 `0.85s` | 短水波脉冲。官方特效包 `UI_FX_BG_WaveShort_F` 自带时序，无包时着色器默认强度为 `0.85`，可用 `sec` 指定时长 |
| 全屏 | `filter tvnoise [intensity\|off]` | `1.0` | `0.00s` | 电视雪花干扰。使用官方特效包 `UI_FX_BG_TvNoise`，无包时着色器默认强度为 `0.75` |
| 全屏 | `filter flash [color=white] [sec]` | `1.000` | `0.40s` | 单次全屏闪白/闪色（15% 上升 + 85% 衰减） |
| 全屏 | `filter vignette [intensity] [sec]` | `1.000` | `0.00s` | 暗角压边 |
| 全屏 | `filter invert [intensity] [sec]` | `1.000` | `0.00s` | 反色滤镜 |
| 全屏 | `filter tint <color> [intensity] [sec]` | `0.700` | `0.00s` | 自定义染色（颜色名或 `#RRGGBB`） |
| 全屏 | `filter clear [sec]` | — | `0.00s` | 清除全部全屏、仅背景与委托滤镜 |
| 仅背景 | `filter bg red [intensity] [sec]` | `0.886` | `0.00s` | 仅背景猩红染色（角色不受影响） |
| 仅背景 | `filter bg gray [intensity] [sec]` | `0.900` | `0.00s` | 仅背景灰阶 |
| 仅背景 | `filter bg sepia [intensity] [sec]` | `1.000` | `0.00s` | 仅背景回忆棕 |
| 仅背景 | `filter bg blur [intensity] [sec]` | `1.000` (`0..3.0`) | `0.00s` | 仅背景景深虚化（角色保持清晰）。0.4.2 修复了强度超过 1 时按 1 播放的问题，旧稿中高于 1 的值现在按实际强度生效，最高为 3。全屏模糊仍以 1 为上限 |
| 仅背景 | `filter bg tint <color> [intensity] [sec]` | `0.700` | `0.00s` | 仅背景自定义染色 |
| 仅背景 | `filter bg clear [sec]` | — | `0.00s` | 清除仅背景滤镜 |

---

## 6. 完整 73 种官方 `BG_*` 视觉特效与 22 种官方转场

### 屏幕粒子

- `rain show` 开始下雨，`rain hide` 停雨。同样用 `show`、`hide` 控制 `snow`（下雪）、`dust`（微尘）、`smoke`（烟雾）和 `speedline`（集中线）。可加 `screen` 前缀，如 `screen rain show`。`speedline s <秒数>` 定时显示集中线。
- 四种天气各自循环发声，隐藏时停声。同种天气重复开启不重启、不叠音，前后烟共用一份声音。集中线不带天气音效，独立于官方 `BG_FocusLine`。
- 屏幕粒子与官方 BGFX 分别控制。`rain`、`snow`、`dust`、`smoke` 分别与 `BG_Rain_L`、`BG_Snow_L`、`BG_Dust_L`、`BG_SandStorm_L` 共用音源。同源循环并存时只听到屏幕粒子，隐藏后仍在场的官方特效声按自身进度继续。官方降雨的音量系数为 0.3，其余三种及四种独立天气为 1。两类声音均受音效总音量和静音设置控制。

### 6.1 `BG_*` 视觉特效指令与核心规则

- `fx show <BG_Name_or_Alias> [intensity=1.0] [bg|front]`：生成官方 BGFX 预制体；支持完整名 `UI_FX_BG_<Name>` / `BG_<Name>`、去前缀短名 `<Name>`（如 `FocusLine`、`Rain_L`）及常用简写（`rain`、`snow`、`dust`、`cherry`、`cherry_sound`、`flashback`、`red`、`gray`、`wave`、`waveshort`、`tvnoise`、`love`、`shining` 等）；传 `bg` 强制整体置于角色后方，省略则按官方 `BG` / `FG` / `Mixed` 分层自动拆分。
- `fx hide <BG_Name>`：移除指定特效及其自动伴随滤镜与音轨。
- `fx audio on|off`：每份新剧本默认 `on`。`off` 立即停止官方 BGFX 伴随音轨，保留画面。`on` 只允许后续触发，不补播已显示的特效。不控制屏幕粒子、环境音、音效、配乐或语音。
- `fx clear`：移除当前全部活跃 BGFX 及伴随音轨。`fx reset` 和无目标的 `fx hide` 效果相同，均保留屏幕粒子和 `fx audio` 开关。自 0.4.2 起，旧稿若依赖清场自动恢复特效声，请在下一次 `fx show` 前显式写 `fx audio on`。

`bgfx show Shader_<预设>` 给当前与后续加载的静态背景、Spine 背景和剧情立绘应用材质滤镜。名称末尾加 `_bg` 时只作用于背景，并恢复立绘原有的着色。每次只启用一个 `Shader_` 预设。`bgfx hide Shader_<预设>` 清除当前同名、同作用域的预设，`bgfx clear`、`bgfx reset` 或无参 `bgfx hide` 清除全部 BGFX 与 `Shader_`。

| 预设 | 强度 |
| :--- | ---: |
| `Shader_gray` | `0.85` |
| `Shader_sepia` | `1.00` |
| `Shader_sepia_brown` | `0.80` |
| `Shader_night_vision` | `0.70` |

`fx` 与 `bgfx` 都可使用下列写法。材质预设不需要另填强度或层级。`Shader_gray` 的强度为 0.85，屏幕滤镜 `filter gray` 的默认强度为 0.9。

| 依次执行 | 执行结果 |
| :--- | :--- |
| `bgfx show Shader_gray` | 背景和剧情立绘都变为灰阶。 |
| `bgfx show Shader_gray_bg` | 只保留背景灰阶，立绘恢复原有着色。 |
| `bgfx hide Shader_gray` | 作用域不匹配，背景仍为灰阶。 |
| `bgfx hide Shader_gray_bg` | 移除背景灰阶，保留其他 BGFX。 |
| `bgfx show Shader_sepia` | 背景和剧情立绘都变为暖棕色。 |
| `bgfx clear` | 清除暖棕材质预设和所有 BGFX。 |

**关键运行规则**：
1. 标记为 **One-Shot** 的特效播完后会**定格在最后一帧**，必须显式调用 `fx hide <BG_Name>` 或 `fx clear` 清理。
2. 32 个官方 BGFX 伴随音轨已自动联动（遵循 SE 音量与静音设置并同步离线导出），支持 `fx audio on|off` 控制。
3. `Mixed` 层级会自动将子节点拆分为角色后方（Back）与角色前方、对话框下方（Front）双层渲染。

### 6.2 完整 73 种官方 `BG_*` 清单（按类别分组）

#### 氛围与烟尘（9 项）

| 官方特效名 | 默认层级 | 类型 | 官方特效名 | 默认层级 | 类型 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `BG_Ash_Black` | Mixed | Loop | `BG_Dust_L` | Mixed | Loop |
| `BG_Ash_Black_2` | BG | Loop | `BG_BigDust_L` | Mixed | Loop |
| `BG_Ash_Gray` | BG | Loop | `BG_Mist_L` | FG | Loop |
| `BG_Ash_Gray_2` | BG | Loop | `BG_SandStorm_L` | Mixed | Loop |
| `BG_Ash_Red` | Mixed | Loop | — | — | — |

#### 遮罩、瞄具与视线（13 项，均为 `FG` + `One-Shot`）

| 官方特效名 | 说明 | 官方特效名 | 说明 |
| :--- | :--- | :--- | :--- |
| `BG_Binocular` | 双筒望远镜视野 | `BG_Periscopic_Sight_Night_Vision` | 潜望镜夜视仪视野 |
| `BG_Telescope` | 单筒望远镜视野 | `BG_EyeClose` | 闭眼遮罩动画 |
| `BG_Telescopic_Sight` | 狙击瞄准镜（日间） | `BG_EyeOpen` | 睁眼遮罩动画 |
| `BG_Telescopic_Sight_Night` | 狙击瞄准镜（夜间） | `BG_TvTurnOff` | CRT 关机收缩 |
| `BG_Telescopic_Sight_Night_Vision` | 狙击瞄准镜（夜视） | `BG_TvTurnOff_Sound` | CRT 关机收缩（音效变体） |
| `BG_Periscopic_Sight` | 潜望镜瞄具（日间） | `BG_FocusLine` | 集中线冲击帧 |
| `BG_Periscopic_Sight_Night` | 潜望镜瞄具（夜间） | — | — |

#### 胶片质感（4 项）

| 官方特效名 | 默认层级 | 类型 | 官方特效名 | 默认层级 | 类型 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `BG_Film_Grain` | FG | Loop | `BG_Film_Grain_notone` | FG | Loop |
| `BG_Film_Grain_BG` | Mixed | Loop | `BG_Film_Grain_notone_BG` | FG | Loop |

#### 滤镜预制与畸变（11 项）

| 官方特效名 | 默认层级 | 类型 | 伴随滤镜 / 说明 |
| :--- | :--- | :--- | :--- |
| `BG_Filter_Flashback` | FG | Loop | 自动伴随 `sepia 1.0` |
| `BG_Filter_Flashback_BG` | BG | Loop | 自动伴随 `bg sepia 1.0` |
| `BG_Filter_Red` | FG | Loop | 全屏红光氛围 |
| `BG_Filter_Red_BG` | BG | Loop | 背景红光氛围 |
| `BG_Filter_Gray` | FG | Loop | 自动伴随 `gray 0.9` |
| `BG_Wave_F` | Mixed | Loop | 持续水波扭曲 |
| `BG_WaveShort_F` | FG | One-Shot | 短促水波扭曲 |
| `BG_TvNoise` | FG | Loop | 电视雪花噪点 |
| `BG_TvNoise_Sound` | FG | Loop | 电视雪花噪点（音效变体） |
| `BG_Flash` | BG | One-Shot | 背景瞬闪 |
| `BG_Flash_Sound` | BG | One-Shot | 背景瞬闪（音效变体） |

#### 战斗、火焰与烟花（9 项）

| 官方特效名 | 默认层级 | 类型 | 官方特效名 | 默认层级 | 类型 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `BG_Fire` | Mixed | Loop | `BG_Ricochet` | FG | One-Shot |
| `BG_ScatterFire_1` | FG | Loop | `BG_Ricochet_2` | FG | One-Shot |
| `BG_ScatterFire_2` | FG | Loop | `BG_Fireworks_L_BGOff_01` | BG | Loop |
| `BG_UnderFire` | FG | Loop | `BG_Fireworks_L_BGOff_02` | BG | Loop |
| `BG_UnderFire_R` | FG | Loop | — | — | — |

#### 天气（6 项）

| 官方特效名 | 默认层级 | 类型 | 官方特效名 | 默认层级 | 类型 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `BG_Rain_L` | FG | Loop | `BG_SnowStorm_Sound` | Mixed | Loop |
| `BG_Snow_L` | FG | Loop | `BG_SnowStorm2_Sound` | Mixed | Loop |
| `BG_Sweetrain_L` | FG | Loop | `BG_Sweetrain_L_Sound` | FG | Loop |

#### 情绪光效与传送（9 项）

| 官方特效名 | 默认层级 | 类型 | 官方特效名 | 默认层级 | 类型 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `BG_Cherryblossom_Fly` | Mixed | Loop | `BG_Shining_L` | BG | Loop |
| `BG_Cherryblossom_Fly_Sound` | Mixed | Loop | `BG_Shining_L_BGOff` | BG | Loop |
| `BG_Love_L` | BG | Loop | `BG_GrowupLight` | FG | Loop |
| `BG_Love_L_BGOff` | BG | Loop | `BG_GrowupLight_Sound_L` | FG | Loop |
| `BG_Teleport` | Mixed | One-Shot | — | — | — |

#### 速度线滚动（12 项，均为 `BG` + `Loop`）

| 方向 | 0.5x 速度 | 1.0x 速度 | 1.5x 速度 |
| :--- | :--- | :--- | :--- |
| 向左滚动 | `BG_ScrollL_0.5` | `BG_ScrollL_1.0` | `BG_ScrollL_1.5` |
| 向右滚动 | `BG_ScrollR_0.5` | `BG_ScrollR_1.0` | `BG_ScrollR_1.5` |
| 向上滚动 | `BG_ScrollT_0.5` | `BG_ScrollT_1.0` | `BG_ScrollT_1.5` |
| 向下滚动 | `BG_ScrollB_0.5` | `BG_ScrollB_1.0` | `BG_ScrollB_1.5` |

### 6.3 转场 (`transition`)

**随剧情行换景**。在 `beat:` / `end beat` 中写 `transition <官方ID>`，或用 `transition <类型> <出幕秒> <收幕秒>` 显式指定类型和时长。

```text
beat:
  transition 1122508889
  spr hideD all
  text hide
  bg set BG_CommitteeRoom_Night_Blur
  bgm set Theme_02
end beat
```

- 出幕结束时，遮罩型效果覆盖全屏，背景交叠效果的叠图达到 alpha = 1。其余子指令在这一帧按书写顺序派发，包括写在 `transition` 前的指令。提交帧保留该端点，从下一帧起采样收幕进度。收幕完成时自动推进，与 Auto 开关无关。
- 官方 ID 按 `ScenarioTransitionExcel` 对应行读取出幕和收幕各自的类型与毫秒时长。同一类型的不同 ID 可以有不同的时长，同一行的两段也可以不等长。`1122508889` 为黑幕各 1 秒，`3785883235` 为白幕各 2 秒。
- 数字编码类型按各阶段的官方资源列解析效果族，并保留表中的两段时长。编码 1–12 均支持两段式换景，其中编码 7–9 对应 `HorSwipe_M`。未知 ID、数字类型缺少对应资源列或效果不受支持均会报告源行错误。
- 全部 15 个官方 `bgoverlap` ID 均支持，也可手写 `transition bgoverlap <出幕秒> <收幕秒>`。例如 `375948222` 对应 `0.2 0.001`。出幕时在旧背景上方、立绘下方线性淡入本拍目标图，中点执行背景与人物等指令，随后同一张叠图线性淡出，结束后推进。目标不可用、本拍没有背景指令，或含多个背景替换、独立渐变时，叠层透明，两段时长仍生效。
- 显式写法的两段时长均为有限的非负秒数。用 `0` 可立即完成该段；即使两段均为 `0`，仍保留中点提交帧，例如 `transition fade 0 0`。
- 一个换景块只接受一条转场和即时舞台指令。背景要立即切换时使用 `bg set <id>`，需要立即隐藏用 `hideD`。音频的起播、淡变等仍按各自指令执行。块内不能使用等待、延迟、文字推进、交互、跳转或其它持有推进权的指令。
- `fade` 为线性黑幕，`fade_white` 为线性白幕。也可用 `CircleTransition`、`HorSwipe_LtoR`、`HorSwipe_RtoL`、`VerSwipe_BtoT`、`VerSwipe_TtoB`、`NoiseTransition`、`TimePass` 调用成对的遮罩曲线。遮罩型名称可带 `UI_FX_` 前缀，省略 `_In` / `_Out` 后缀。
- 快进完成当前换景；跳章或重新定位时清理在途遮罩。传入块内行号时从块头开始。

**单段资源播放**。

指令语法：`transition <OfficialName> [duration] [color]`（可选颜色：`black` 默认、`white`、`#RRGGBB`；亦可写作 `UI_FX_<OfficialName>`）；亦可直接用 `fx show <OfficialName>` 或 `fx show UI_FX_<OfficialName>` 按默认时长调用；清理用 `transition clear`。显式时长须为有限数值，非法时长会标记源行并继续执行。

| 官方转场名 | 标准指令 | 方向 | 默认时长 | 结束自动隐藏 |
| :--- | :--- | :--- | ---: | :--- |
| `UI_FX_CircleTransition` | `transition CircleTransition` | Full | `3.0s` | 是 |
| `UI_FX_CircleTransition_In` | `transition CircleTransition_In` | In | `1.0s` | 否（保持遮黑） |
| `UI_FX_CircleTransition_Out` | `transition CircleTransition_Out` | Out | `1.0s` | 是 |
| `UI_FX_HorSwipe_LtoR` | `transition HorSwipe_LtoR` | Full | `2.0s` | 是 |
| `UI_FX_HorSwipe_LtoR_In` | `transition HorSwipe_LtoR_In` | In | `1.0s` | 否（保持遮黑） |
| `UI_FX_HorSwipe_LtoR_Out` | `transition HorSwipe_LtoR_Out` | Out | `1.0s` | 是 |
| `UI_FX_HorSwipe_RtoL` | `transition HorSwipe_RtoL` | Full | `2.0s` | 是 |
| `UI_FX_HorSwipe_RtoL_In` | `transition HorSwipe_RtoL_In` | In | `1.0s` | 否（保持遮黑） |
| `UI_FX_HorSwipe_RtoL_Out` | `transition HorSwipe_RtoL_Out` | Out | `1.0s` | 是 |
| `UI_FX_HorSwipe_M_In` | `transition HorSwipe_M_In` 或 `transition HorSwipe_M` | In（单段，mode 100） | `1.5s` | 是（揭开画面） |
| `UI_FX_HorSwipe_M_Out` | `transition HorSwipe_M_Out` | Out | `1.5s` | 否（合拢后保持遮盖，`hides_on_end = false`） |
| `UI_FX_VerSwipe_BtoT` | `transition VerSwipe_BtoT` | Full | `2.0s` | 是 |
| `UI_FX_VerSwipe_BtoT_In` | `transition VerSwipe_BtoT_In` | In | `1.0s` | 否（保持遮黑） |
| `UI_FX_VerSwipe_BtoT_Out` | `transition VerSwipe_BtoT_Out` | Out | `1.0s` | 是 |
| `UI_FX_VerSwipe_TtoB` | `transition VerSwipe_TtoB` | Full | `2.0s` | 是 |
| `UI_FX_VerSwipe_TtoB_In` | `transition VerSwipe_TtoB_In` | In | `1.0s` | 否（保持遮黑） |
| `UI_FX_VerSwipe_TtoB_Out` | `transition VerSwipe_TtoB_Out` | Out | `1.0s` | 是 |
| `UI_FX_NoiseTransition` | `transition NoiseTransition` | Full | `2.0s` | 是 |
| `UI_FX_NoiseTransition_In` | `transition NoiseTransition_In` | In | `1.0s` | 否（保持遮黑） |
| `UI_FX_NoiseTransition_Out` | `transition NoiseTransition_Out` | Out | `1.0s` | 是 |
| `UI_FX_TimePass_In` | `transition TimePass_In` | In | `1.0s` | 否（保持遮黑） |
| `UI_FX_TimePass_Out` | `transition TimePass_Out` | Out | `1.0s` | 是 |

标准切场写法：

```text
transition HorSwipe_LtoR_In
wait 1.0
spr hideD all
bg set bg_next
transition HorSwipe_LtoR_Out
wait 1.0
```

---

## 7. 对话、选项分支、地点牌、字幕、节拍与结局

### 7.1 对话系统

- **推荐高级语法**（预处理器自动展开为槽位、表情、情绪、动作、语音与 `th` 高亮）：
  - 角色发言：`<id>: "台词内容"`（透明语法糖：绑定立绘的 `char` / `load spr|char|custom` 角色展开为高亮对白 `th`，自动高亮发言人并压暗其余在场角色至 `0.41`；未绑定立绘的临时署名、显式 `spr=none` NPC 与旁白展开为普通对白 `t`，仅显示文字、不改变场上任何立绘亮度。若需已绑定角色发言也不自动切明暗，可直接使用底层 `t` 配合 `spr hl <id>` 手动控灯）
  - 同一角色用 `al`、`ar`、`move` 或 `movex` 指定目标槽位后，紧接的对白重复该槽位时保留移动。例如 `spr al a@f5` 后接 `a(03, f5): "到了。"` 会继续滑入。使用 `movexy` 后，紧接的对白请留空站位，例如 `a(03): "到了。"`。改选其他槽位或单独写 `spr pos a@f5` 会立即定位。
  - 多人齐声发言：`<id1>+<id2>+...[(...)]: "台词内容"`（只对在场角色调整亮度，所列角色为 `1.0`，其余为 `0.41`；省略 `name=` 时自动以 `&` 拼接显示名，省略 `club=` 时取首个非空社团）；`all[(name="...", club="...")]: "台词内容"`（同时高亮全部在场角色，姓名和社团默认留空。例如 `all(name="大家"): "收到！"`）
  - 对白（含多人齐声）和旁白单独使用 `voice=` 时，展开为 `voice play <id> once`，单次播放，不继承此前的 `voice loop` 设置。与 `talk=` 同用时由 `l2d talk` 同步播放语音。
  - 带修饰符发言：`<id>(<expr>, <Emoticon>, <action>, pos=<slot>, voice=<id_or_rel_path>, talk=<l2d_slot>, name="<临时名>", club="<临时社团>", tc): "台词内容"`（黑影或未揭名阶段推荐用全角 `name="？？？", club=""` 与 `voice=` 同行绑定；中文剧情严禁使用半角 `???`。加入 `tc` 修饰符后，该行保留发言角色高亮及全部修饰符，打字完成后立即自动继续下一行，不等待点击、自动推进延时或语音结束；在 `beat:` 块内按整拍规则决定。若自定义表情名恰为 `tc`，请用 `state=tc` 显式指定）
  - 纯旁白：`"旁白内容"`（无名字、无社团）；如需打字完成后自动继续，可写作 `_(tc): "旁白内容"`
- **底层对话指令**（**必须**使用反引号 `` ` `` 包裹三个字段；**严禁写成双引号 `t "..." "" "..."`**，否则引擎会判定格式错误并静默跳过该行，导致无字幕且语音与下一句台词抢拍）：
  - `` th <id|id1+id2+...|all> `<名称>` `<社团>` `<正文>` ``：阻塞对话，自动高亮单个 `<id>`、多个 `+` 拼接角色或全部在场角色（`all`）为 `1.0`，其余在场角色压暗为 `0.41`
  - `` t `<名称>` `<社团>` `<正文>` ``：阻塞对话（旁白或无立绘角色发言），保持当前在场角色亮度（空社团写作 `` `` ``，如 `` t `？？？` `` `台词` ``）
  - `` tc `<名称>` `<社团>` `<正文>` ``：更新对话框并保持当前在场角色亮度。单独成行时等打字完成后自动推进，无需点击。在 `beat:` 内由整拍的推进规则决定何时继续。
- **对话框样式与富文本**：
  - `text mode`、`text size`、`text lang`、`text font` 和 `text interval` 可用 `at` 或 `delay` 延迟设置。跳到后续行时，能够用明确等待推算时间的部分按顺播恢复，尚未到期的设置继续计时。例如 `at .25 text size big` 后 `wait .1`，下一句开始后还要等约 0.15 秒才会放大。
  - `text mode auto|box|frameless`：默认 `auto` 在普通背景、Spine 背景及记忆大厅中均使用底部渐变对话框。`box` 显式选择该样式；`frameless` 选择舞台下部左上对齐的无框对白。说话人非空时自动补行首横线，旁白不补。无框正文在打字前整句试排，超出可用空间时每次减 2 个设计单位，不改下一句的起始字号。无框对白的注音字号取正文起始字号的 42%（取整），随整句等比缩放。内联 `<size>` 只改变被标注的正文，不单独放大注音。
  - `text size small|medium|big|<N>`：两种对白共用字号设置，切换模式时保留。`medium` 恢复各自默认值。有框正文按设计值 64 适配，日文字体另乘 0.95。无框正文沿用 1920×1080 下的 42，默认和显式字号都随舞台等比适配。`small` 和 `big` 仍对应 32 和 60。正整数按原有字号单位指定（限制在 12–160），`text size 44` 仍指定 44。普通对白在 1920×1080、默认字号下的基线步长约为 59.7 px。合法字号切换保留已显示的文字和打字进度，包括已开始的停顿。
  - `text font <FontName>`：切换剧本字体。自定义字体支持独立的 `.otf`、`.ttf`、`.ttc` 文件，可按文件名指定（可省略扩展名），同名时优先于系统字体。设置中选定的字体或剧本显式指定的字体可覆盖默认值。`text font jp-reference` 可显式选择日服校对字体。
  - `text lang zh|ja`：在 `load end` 后指定后续文本语言。每个剧本从 `zh` 开始。写 `text lang ja` 后，纯汉字台词也按日文显示。写 `text lang zh` 会恢复切换日文字体前的字体，包括用户设置的字体或剧本指定的字体。语言由作者指定，台词内容不触发切换。
  - **默认中文字体**使用内置资源圆体。对白、旁白、普通选项、字幕和注音使用 Regular，姓名、所属和地点使用 Bold，右上角 AUTO 和 MENU 使用 Medium 斜体。用 `text font default` 恢复播放器设置中的字体，未自选时恢复内置默认字体。
  - **字体目录**仅扫描 `Data/Fonts/` 和 `Extra/Fonts/` 第一层。自定义字体放在 `Extra/Fonts/`，按名称指定时优先匹配同名自定义文件。`Data/Fonts/` 随包提供日服参考字体（`ShinMGoUpr-Medium.otf`、`ShinMGoUpr-DeBold.otf`）；若用户自行放入国服参考字体或备用包，也可显式指定。
    - 国服（用户自备可选）：将 `MainFont.otf` 与 `MainFont_Bold.otf`（或备用包 `cn-scenario-fonts.bundle`）放入字体目录后，可用 `text font MainFont` / `text font MainFont_Bold` 显式指定；未提供时自动回退内置资源圆体。
    - 日服（随包提供）：`ShinMGoUpr-Medium.otf` 和 `ShinMGoUpr-DeBold.otf`，备用包为 `arisstudio-jp-reference-fonts`（无扩展名）。
  - **ZIP 自动导入**在扫描字体前执行。两个目录中的 ZIP 都按文件名平铺导入到原目录，忽略包内的子目录层级。
    - `Data/Fonts/` 导入字体文件、`.bundle` 和 `arisstudio-jp-reference-fonts`，始终保留 ZIP。
    - `Extra/Fonts/` 只导入字体文件。成功后删除原 ZIP，但只要包内含 `.bundle` 或 `arisstudio-jp-reference-fonts`，就保留原 ZIP，混合包也只导入其中的字体文件。
    - 导入失败时保留原 ZIP 并回滚本次新增文件。日志中的 `Font ZIP retained` 给出包名和原因。
    - 每个 ZIP 最多 257 MiB、256 个条目。单个条目和全部条目解压后的大小均不得超过 256 MiB，未导入的条目也计入总量。
    - 拒绝绝对路径、`..` 路径穿越、符号链接、重解析点和特殊文件。校验条目长度、CRC 和待导入的字体内容。需保留原包时跳过已安装的同名文件。其余待导入文件如有重名或与现有文件、目录冲突，整包导入失败，不覆盖原文件。
  - `text bgAlpha <值> [秒=0]` 只调有框对白的背景。0 隐去底色，0.5 保留一半底色，1 恢复原渐变（默认）。不影响姓名、社团、正文或无框字幕。线性过渡不阻塞，隐藏再显示时保留。
  - `text interval <sec>`：逐字打字间隔，默认 `0.04s`。普通标点使用基础间隔，`[wa:毫秒]` 指定的停顿另计。
    - 有框对白和旁白中，两段正文之间的单个 `#n`、`<br>` 或已解析的换行只负责排版。`甲#n乙` 与 `甲乙` 的字间隔相同。默认速度下，`甲[wa:240]#n乙` 可保留旧版的 `0.28s` 跨行节奏。
    - 无框对白、独立逐字字幕、首尾换行、连续换行和注音标记内部的换行保留旧规则。打字器读到这类换行且后面还有文字时，换行本身占一个字间隔并额外停留 `0.20s`。
  - 隐藏对话框 · `text hide` 结束当前打字并隐藏对话框，保留无框字幕。`ui hide text` 只暂时隐藏界面，可用 `ui show text` 恢复。隐藏期间执行 `text hide` 后，恢复界面不会显示已结束的旧句或空框。之后新开始的有框对白立即显示。
  - 富文本与内联标记：
    - Unity 富文本：`\n`、`#n` 或 `<br>` 换行、`<b>...</b>`、`<i>...</i>`、`<color=#RRGGBB>...</color>`、`<size=N>...</size>`
    - 使用国服字面时，整段对白或日志正文由单一 `<b>...</b>` 包裹会使用真实粗体字面。段内局部加粗仍使用 Unity 富文本样式。
    - 官方 NGUI / BBCode：`[RRGGBB]...[-]` 十六进制染色、`[b]...[/b]` 加粗、`[i]...[/i]` 斜体、`[size=N]...[/size]` 字号；自动识别并静默剥离 `[c]`/`[/c]`、`[u]`/`[/u]`、`[s]`/`[/s]`、`[sub]`/`[/sub]`、`[sup]`/`[/sup]`、`[url]`/`[/url]`、`[SUF=...]`
    - 玩家称呼占位符：`[USERNAME]` 是玩家个人姓名（默认 `Sensei`），`[CALLNAME]` 是学生对玩家的称呼（默认 `老师`），同时用作对话历史记录（Log）中玩家回复的发言人标题。两项分别按剧本 `user` 指令、会话传入值、播放器「设置 → Text」本地保存值、默认值的顺序取值，详见第 10 节。
    - 注音与停顿：`[ruby=注音]本体[/ruby]`（支持对话框、10 槽无框字幕、分支选项与章节卡行内注音）、`[wa:ms]`（逐字打字中途停顿指定毫秒，如 `[wa:300]`）
    - 有框对白在本体打完后显示注音。注音与章节卡、下集预告主标题中的注音均在本体宽度内排版，过长时会缩小或换行。中日文章节卡的显式 `<size=N>` 按指定字号显示。

### 7.2 老师回复与分支跳转

| 指令语法 | 说明 |
| :--- | :--- |
| `sensei: "<文本>"` | 单选项老师回复按钮，点击后继续下一行 |
| `sensei: "<选项1>" \| "<选项2>"` | 多选项老师回复按钮，全部汇合至下一行 |
| `choice` / `- "<选项>"` / `end choice` | 结构化内联分支块（推荐；最多 3 个标准按钮，自动生成跳转与汇合点） |
| `` button `<文案1>` `<目标1>` [`<文案2>` `<目标2>` ...] `` | 底层显式分支按钮（支持数字键 1–9） |
| `` buttonS <1基序号> `<文案1>` `<目标1>` ... `` | 定时分支按钮，`2.0s` 后自动选中指定序号 |
| `target <label>` / `jump <label>` | 定义跳转锚点 / 无条件跳转至锚点 |
| `targets` | 单独写一行，或播放时按 D 打开调试台，输入后按回车。按原稿顺序列出当前剧本生效的 `target` 名称和从 1 起的行号。重名不分大小写，只列最后一处。自动生成的分支标记不列出。没有可核对的声明时不追加列表，已有日志保留。ASB 需有内容与编译时一致的同名 TXT 才能核对。不改变跳转、播放进度或导出画面。 |
| `bookmark <id>` / `loop <id>` | 定义循环书签 / 回跳至指定书签（兼容跳回 `target` 锚点） |
| `sensei(showscript=off): "走吧。"` | 仅此组老师回复隐藏上一句对白。`showscript=on` 保留可见对白，省略时跟随播放设置 |
| `choice(showscript=on):` / `choice(2, showscript=off):` | 仅此组分支保留或隐藏上一句对白。参数可与限时选项序号合用，分支正文与 `end choice` 不变 |
| `option showscript on\|off` | 设置后续老师回复和普通选项的默认行为，保留上一句可见对白（`on`，默认，对应 `[s]`）或隐藏它（`off`，对应 `[ns]`）。设置持续到再次切换或剧本重置 |
| `auto select on\|off` | 同时控制实时 Auto 下的普通分支与提问自动选择。普通分支按 `2.0s × 选项数` 倒计时后选择首项（默认 `on`） |

`sensei:`、`choice`、`button`、`buttonS` 的按钮同时出现并在 0.25 秒内同步放大。点击后只有选中项放大、闪烁淡出，其他按钮保留到剧情推进。组内的 `showscript=on|off` 优先于播放设置，作用于整组按钮，不改变下一组的设置。开启后不会补显示已隐藏的对白或复述选项文字。

#### 触摸热区与提问

`touch <x> <y> <w> <h>` 接受四个有限数值。以舞台中心为原点，X 向右、Y 向上。位置与尺寸均乘以 `min(舞台宽 / 2960, 舞台高 / 1440)`，宽高缩放前向零截断，最小为 2。热区可与同拍的舞台效果组合。点击热区后进入下一拍，热区外点击和 Auto 都会继续等待。离线视频导出在热区等待 1 秒后推进。

`question "标题":` 或 `question <charId> "标题":` 开始提问，`end question` 闭合。选项按书写顺序显示。方括号内可写有符号十进制 Int64 组号，省略时使用该选项在本题中的一基序号。每题的组号必须唯一。箭头后写单个目标标签，也可用内联子块，空分支进入常规后继。

```text
target ask
question aris "先调查哪里？":
  [2] "控制台" -> console
  [3] "门锁":
    "门锁有划痕。"
    jump ask
  [1] "储物柜" -> cabinet
end question
jump after
target console
jump ask
target cabinet
jump ask
target after
```

同一剧情会话中，跳回相同提问行会保留已选组号。已用项以 70% 不透明度显示，仍可手选。面板入场 `0.3833s`，保持按钮交互状态。实时同时开启 Auto 与 `auto select`，或离线导出时，提问块的首个未用选项显示倒计时，等待秒数为未用项数 × 2。上例依次选择 2、3、1，各等待 6、4、2 秒。选择后播放选中动画再跳转。空题或全部用完时直接继续本题之后的剧情。重载或重置剧情会清空记录。普通选项（`choice` / `button` / `sensei`）在离线导出中默认不显示倒计时环，需在 `--export-config` 中设置 `showChoiceCountdown: true` 才会渲染官方 Auto 倒计时条。编译版可用同名语言 `.str` 覆盖标题及各项文字，缺键时保留原文。

### 7.3 地点牌 (`label`)、章节卡 (`banner`) 与 10 槽无框字幕 (`st` / `stm` / `str`)

| 指令语法 | 时长 / 阻塞 | 说明 |
| :--- | :--- | :--- |
| `label "<文本>"` | `3.5s` 非阻塞 | 官方左上角地点牌（字号 `62` NGUI 单位，约 0.55s 淡入 + 2.3s 停留 + 0.65s 淡出，峰值透明度 0.941，适配 SafeArea）。每次发出都会重新淡入。支持延迟。跳到明确等待之后时，未到期继续等待，已出现则从相应进度继续。 |
| `banner "<标题>"` | `3.00s`，有后续指令时再淡出 `0.50s` | 官方 `UIAni_Scenario_Title` 单行章节标题卡（全舞台毛玻璃模糊/暗幕/白横幅纵向展开/文字微推缩放，模糊区间 `0–3.0s`，动画结束自动推进，手动模式同样生效）。毛玻璃在激活首帧对当前舞台做一次性静态抓拍；若执行前尚未设置背景、已切入黑幕，或前接非零时长的背景淡入尚未 `wait` 完成，则抓拍底为纯深灰/纯黑 |
| `banner2 "<章节号>" "<主标题>"` | `3.00s`，有后续指令时再淡出 `0.50s` | 旧稿兼容（0.4.2 起）：`banner2 "正文"` 只有一个参数时，正文按 `banner "正文"` 居中显示，无章节号和黄线。显式写出第二个参数（即使为空）仍按双参处理。新稿单行用 `banner`。官方 `UIAni_Scenario_Title` 双行标题卡（上方章节号带黄色短横线，下方显示主标题，模糊区间 `0–3.0s`，动画结束自动推进，手动模式同样生效）。毛玻璃在激活首帧对当前舞台做一次性静态抓拍；若执行前尚未设置背景、已切入黑幕，或前接非零时长的背景淡入尚未 `wait` 完成，则抓拍底为纯深灰/纯黑 |
| `nextepisode "<幕号>" "<标题>" [bg=<bg_id>]` | `3.35s` 自动推进 | 官方 `UIAni_Scenario_NextEpisode` 下一幕过场卡（模糊区间 `0.1–0.4667s`，上下黑幕 `0.567s` 拉开 + 可选预览图 `1.8x→1.0x` 冲击缩放入场 + 白横幅展开 + ~2s 停留 + `2.90..3.35s` 平滑收黑自动衔接下一幕，支持点击跳过；亦支持单标题 `nextepisode "<标题>"`） |
| `st [x] [y] [instant\|serial\|smooth] [size] [next=now\|done] "<文本>"` | 默认等待推进 | 10 槽并发左对齐无框屏幕大字（自动分配空闲槽位叠加显示，默认字号 `46`，`smooth` 为 `2.0s` EaseOutQuad 淡入；支持 `x=` `y=` `size=` `mode=` `slot=0..9` `align=left\|center\|right` `solo` 及 `[ruby=...]` 注音，自适应 21:9/4:3 SafeArea） |
| `st [-1200,-530] size=60 serial next=now "雨停了。"` | 字号默认 60 | 带方括号的坐标对紧跟指令名。左上锚定。右上用 `str [1200,0]`，居中用 `stm [0,0]`。 |
| `stm [y] [instant\|serial\|smooth] [size] [next=now\|done] "<文本>"` | 默认等待推进 | 10 槽居中字幕。坐标和字号使用 2960×1440 参考画布的单位，随画幅等比适配。Y 向上为正，`#n` 显式换行。1920×1080 下，字号 64 对应约 41.5 px，该字号的行间基线步长约 57 px。 |
| `str [x] [y] [instant\|serial\|smooth] [size] [next=now\|done] "<文本>"` | 默认等待推进 | 10 槽并发右对齐无框屏幕大字 |
| `st fadeout [2.0]` | `2.0s` 淡出，等待输入或 Auto 推进 | 淡出字幕，按 EaseOutQuad 先快后慢地渐隐全部无框字幕。0 秒立即清空。可在同一 `beat:` 内与正数等待合用，由等待时长决定下一行何时开始 |
| `st clear` | `0.0s` | 清空字幕，立即清空全部 10 个槽位的无框字幕 |

**坐标对。** 方括号和逗号都要写。X、Y 为有限数值，原点在舞台中心，向右、向上为正。按 2960×1440 等比适配，缩放取有效宽度除以 2960 与有效高度除以 1440 中的较小值。左对齐预设用 `st [-1200,0]`，底部用 `st [-1200,-530]`。字号取 0～256 的整数，0 不绘制、不占槽。仅用 `#n` 换行，超出画面会裁切。允许逗号两侧有空格，不可重复或与裸坐标、`x=`、`y=`、`anchor=bottom` 混用。引号内的坐标按正文处理。

**旧稿。** 旧版曾忽略指令名后完整的坐标对，现在会生效。去掉坐标对可恢复原布局。无坐标对时普通字幕默认字号 46，`st` 和 `str` 保留作者画布、安全边距和自动折行，`stm` 保留参考画布和原有位置参数规则。

省略 `next` 时等待点击或自动推进。`next=now` 在字幕开始显示时就继续，`next=done` 等逐字或渐显结束再继续，立即显示时两者相同。`st anchor=bottom serial next=now "雨停了。"` 使用底部区域，左右各留 200、高 400，左上对齐，默认字号 42。居中示例为 `stm serial next=done "早安。"`。

> 说明：连续调用 `st` / `stm` / `str` 会在最多 10 个槽位上并发叠加展示（传 `solo` 或 `clear=true` 可单条覆盖清空）；若未正在执行 `st fadeout`，进入常规对话、按钮、章节卡或结局时会自动清除静止的无框字幕。

### 7.4 节拍控制、自动播放与流程指令

| 指令语法 | 说明 |
| :--- | :--- |
| `wait <sec>` | 等待有限的非负秒数。独立使用时占一行，在 beat 内声明整行等待 |
| `at <sec> <command>` | 非阻塞定时触发，延迟 `<sec>` 秒后异步执行单条指令。跳行或指定行导出时，单人和多人立绘的登退场、移动、亮度、表情和气泡均扣除已过的显式等待，未到时继续等待。已触发的登场、移动和亮度按落稳状态重建，已触发的气泡不重播。能按显式等待确定进度时，近景及还原、角色滤镜、换肤、通讯、剪影、故障、倒地和动作复位按实际触发顺序恢复，未到期的继续等待。普通表情、立绘显隐（show、showD、hide、hideD）、立绘 Spine 动画与清轨按顺播帧触发。恢复自定义轨道的进度和清轨或切表情实际重启的待机、表情进度。无法确定停留时沿用原恢复方式 |
| `next` | 等待显式输入。Auto 开启时仍需输入。只接受进入本行后下一帧起的输入。离线导出按导出的 Auto 秒数模拟输入 |
| `=` | 手动暂停断点，等待点击或 Auto 计时器推进 |
| `auto long\|default\|short\|veryshort\|<sec>` | 设置 Auto 推进等待时长：官方四档分别为 **`3.0s`** / **`1.5s`** / **`0.75s`** / **`0.375s`** |
| `auto waitvoice on\|off` | 旧指令，无效果。Auto 与离线导出会等待当前非循环剧情语音及进行中的 L2D 语音序列播放结束后再开始计时；循环语音不阻塞推进，离线导出使用逐帧时钟 |
| `auto select on\|off` | Auto 模式下按 `2.0s × 选项数` 倒计时后选择普通分支的首项（默认 `on`） |
| `user name "<名称>"` / `user callname "<称呼>"` | 仅在当前剧本内替换 `[USERNAME]` / `[CALLNAME]`，重新加载时清除，不写入本地设置 |
| `skip title "<标题>"` / `skip summary "<摘要>"` | 设定剧情跳过弹窗展示的章节标题与剧情梗概 |
| `ui hide\|show [all\|menu\|text]` / `ui hideD\|showD [all\|menu\|text]` | 平滑淡入淡出或瞬时（`hideD`/`showD`）隐藏/恢复指定 UI 层 |
| `video play <id> [full]` / `video stop` | 播放预加载剧情视频前停止 BGM、独立环境音、剧情音效和语音。视频结束、跳过或失败后继续执行。`full` 覆盖对话框。离线导出会录入视频画面，并通过 FFmpeg 解码同步混入视频内嵌音轨 |
| `video pause` / `video resume` | 视频占行期间，剧本暂停须有可达的恢复或停止，例如仍待触发的定时恢复，或当前 beat 后续子命令中的恢复。视频行之后的串行恢复须等该行完成。若暂停触发时缺少可达路径，播放器会略过暂停并提示源行。交互播放时可在调试台直接暂停，再由操作员恢复 |
| `script switch <相对路径>` | 从 `0Txt/` 根目录换稿。`script switch 第一章/a` 和 `script switch 第一章/a.txt` 均加载 `第一章/a.txt`。路径含空格时写 `script switch "第一章/下一 幕"`。只接受一个路径，不接受绝对路径或 `..`。目标为 `d.txt.txt` 或 `d.asb.txt` 时可写完整文件名。换稿成功后从首行继续，保留原播放模式，手动仍为 `Play`，`Auto` 继续自动播放。离线导出也从首行继续。导出设置中的分支选项只适用于起始剧本，换稿后使用各选择的第 1 项。导出遇到换稿错误会报告源行、目标剧本及原因 |
| `ChangeTxt <script_name>` | 兼容旧稿。同样从 `0Txt/` 加载，只取空白分隔的第一个参数，加引号也不能包含空格。去掉一个可选的 `.txt` 后缀后，以 `.asb` 结尾时读取编译稿。新稿换到 TXT 用 `script switch`。`end changetxt` 不用于换稿 |

#### 同一剧情行（beat）

`beat:` 与 `end beat` 把多条本地命令合成一条剧情行。子命令按书写次序执行，全部执行后由本行的推进条件决定何时继续。没有推进条件的演出行会直接继续。大型 beat 分帧执行子指令，所有子指令执行完成后才提交本行。

```text
beat:
  se play SE_Book_02
  wait 1.5
end beat
beat:
  transition CircleTransition 1.0
end beat
stm 500 smooth 64 "連邦捜査部の先生へ"
next
end finish
```

- 一行最多一条 `wait`。标题、单个交互控件、`next` 和作者断点 `=` 优先于正数等待。正数等待优先于文字、转场和媒体，并独立于 Auto 计时。
- 同行的媒体、转场、文字按该顺序占用推进权。相应媒体或转场结束时继续。文字打字期间点击会补全显示，后续点击或语音结束后的 Auto 计时可推进。
- 使用官方 ID 或显式写有两个时长的转场块执行 [随剧情行换景](#63-转场-transition)，由收幕独占推进权。
- 每个块最多放一条文字或屏幕文字、一条转场和一个媒体。`next`、`=`、标题与选择控件共用一个交互位置。分支块、跳转和标签声明、循环、换稿与结尾指令需独立成行。`at` 和 `delay` 可嵌套，每层依次计时。子指令限于不持有推进权的命令，包含阻塞子指令的宏整条拒绝。
- `--line`、编辑器预览和导出从块内源行开始时，统一从该块开头执行。
- 离线导出的选项行号指向剧情行行首。beat 含老师回复时，从 `beat:` 所在行配置回复，等块内子命令全部执行后开始计选择等待时间。

- 点击、快捷键、滚轮和快进都从剧情行进入后的下一帧起响应。跳章跳到已装载剧本的跳过位置，并取消在途的换稿或预览启动。
- `bookmark [set] <id>` 注册本地书签后立即推进（兼容省略或保留 `set` 关键字）。回到同一书签时会生成新的入行序号。

### 7.5 官方结局 (`end`)

`end continue` 与 `end finish` 均支持按住 `Ctrl` 快进。章节结束或跳过至结束时停止仍在播放的剧情 SE。进入纯黑阶段后，右上角 `AUTO` / `MENU` 隐藏，`A` 和 `H` 键无效。

完结或待续默认结束播放。要在动画后继续剧情，在同一分支紧接一条 `end clear`，中间只允许空行或注释。动画完整播放后清除片尾、恢复前景，上一句对白不会重新出现。隔着等待、跳转、目标或分支合流时仍结束播放。

离线导出将中途片尾计入正片。尾长从真正结束播放的结尾触发帧起算。即使设为 0 秒，也会保留完整的 `end finish` 或 `end continue` 动画。

| 指令语法 | 总时长 | 演出细节 |
| :--- | ---: | :--- |
| `end continue [keepbgm]` | `3.000s` | 官方 "To Be Continued..." 过场（0.5s 前景 UI 淡出 + 2.5s 压暗/模糊/文字滑入/黑边）；默认 1.2s 淡出 BGM，传 `keepbgm` 保留音乐。模糊与压暗作用于当前舞台画面；若执行前尚未设置背景或已切入黑幕，则压暗底为纯黑 |
| `end finish "<标题>" [extended] [keepbgm] [mute]` | 默认 `4.167s`（主体 `3.667s`） / `extended` `6.300s`（主体 `5.800s`） | 官方章节完结盖章过场（`0.50s` 前景 UI 淡出 + 官方原速 `3.667s` 主体，全舞台毛玻璃模糊、粗体投影文字、从盖章段起算，`0.4833s` 出现残影，`0.6333s` 主章开始缩小，`0.8167s` 残影结束，`0.9000s` 回弹到原大，`0.9167s` 触发 `UI_Stamp_ST_01.wav`，`mute` 关闭盖章音效）；传 `extended`（或别名 `slow`）切换为延长停留版 `6.300s`（主体 `5.800s`，含 `3.0s` 盖章停留），同时向后兼容显式 `official` 标记；默认 `1.2s` 淡出 BGM，播放期间锁定常规点击推进（支持 `Ctrl` 快进归位）。模糊与压暗作用于当前舞台画面；若执行前尚未设置背景或已切入黑幕，则压暗底为纯黑 |
| `end clear` | `0.000s` | 清除片尾并恢复前景 UI。单独使用时保留当前对白和背景 |

---

## 8. 音频系统与完整 L2D 记忆大厅演出

### 8.1 背景音乐 (`bgm`)、环境音 (`amb`)、音效 (`se`) 与语音 (`voice`)

| 通道 | 指令语法 | 说明 |
| :--- | :--- | :--- |
| BGM | `bgm <官方数字ID> [fade [sec=0.8]]` | 按官方 BGM 表的 ID 隐式预加载并播放。如 `bgm 10034`，等效于 `bgm set 10034` |
| BGM | `bgm set <id> [fade [sec=0.8]]` | 循环播放 BGM。默认换曲先用 **`0.5s`** 淡出并停止旧曲，再起播新曲。没有手动循环区间的新曲默认用 **`0.5s`** 起播淡入。重复设置正在播放或等待起播的同一首曲目时保持进度。`fade` 为淡出和淡入各指定 `sec` |
| BGM | `bgm crossfade <id> [sec=1.0]` | 按 `sec` 淡出旧曲，停止后按 `sec` 淡入新曲 |
| BGM | `bgm duck on\|off [factor=0.55]` | 语音播放期间自动压低 BGM 音量（默认 `off`；可直接传衰减倍率如 `bgm duck 0.5`） |
| BGM | `bgm play` / `bgm pause` / `bgm stop [fade [sec=1.0]]` | 恢复、暂停或停止（可选淡出） |
| BGM | `bgm vol <0..1>` / `bgm fade <targetVol> <sec>` / `bgm down [sec=0.5]` | `vol` 设定逻辑音量（默认 `0.3`），显式 `bgm vol 0` 换曲后仍静音。`fade` 线性渐变。`down` 默认按非缩放时间用 `0.5s` 淡出并停轨，保留 `logicalVolume`，可显式指定秒数 |
| BGM | `bgm loop <id> default` | 默认循环。清除此 ID 或别名先前的剧本覆盖，按个人设置、官方区间、全曲的顺序取值。必须写目标 |
| BGM | `bgm loop <id> full` | 忽略该曲的个人和官方区间，重新启用全曲循环。保留进度和音量，不自动起播、继续或切歌。必须指定目标，末词仅接受无引号的小写 `full` |
| BGM | `bgm loop <id> off` / `bgm loop <id> reset` | `off` 设为全曲，`reset` 恢复官方表值，无区间则用全曲。两者均跳过个人设置 |
| BGM | `bgm loop [id] <startSec> <endSec>` | 指定区间。起点非负，终点不得超过曲长，区间至少 `0.1s`。过短时保留原循环和正在进行的切曲 |
| BGM | `bgm once` / `bgm loop` | 当前音乐单次播放或重新启用循环。单次播放在有效个人区间终点或曲尾停止，不切歌、不重播 |
| Ambience | `amb load <id> <filename>` / `load amb <id> <filename>` | 预加载独立循环环境音轨（优先 `Data/Ambience/`，回退 `SoundEffect/`、`Bgm/`）；与 `load` 一致，须独立成行，不可置于 `beat:` 或 `at`/`delay` 内 |
| Ambience | `amb play <id> [fadeSec=0.5] [vol=1.0]` / `amb crossfade <id> [fadeSec=1.0] [vol]` | 淡入或双通道交叉淡入播放独立环境音（雨声、蝉鸣、人群等，**不受 `se stop` 影响**） |
| Ambience | `amb pause` / `amb resume` / `amb stop [fadeSec=0.5]` / `amb vol <0..1> [fadeSec=0.3]` | 暂停、恢复、平滑淡出停止或调整环境音音量 |
| SE | `se play <id> [once\|loop]` / `se loop <id>` | 省略方式沿用该 ID 的设置，初始单次。显式 once 或 loop 仅覆盖本次。起播替换同 ID 全部循环（含暂停），单次和其他 ID 可叠放 |
| SE | `se mode <id> once\|loop` | 设置该 ID 已有及后续实例的播放方式。保持播放位置及暂停状态，单次播完当前一轮即停。停止保留设置，重载或换稿清空 |
| SE | `se stop [id]` / `se pause [id]` / `se once [id]` / `se play` | 停止、暂停、取消循环或恢复。无参 `once` 只取消最后使用通道的循环，无参 `play` 恢复所有已暂停通道，无参停止或暂停作用于全部 |
| SE 音量 | `se vol <0..1>` / `se vol <id> <0..1> [秒]` | 全局立即生效。指定 ID 时同 ID 的现有及后续实例共享音量，其他 ID 独立。1 为原音量，0 静音不停播。省略或填 0 秒立即生效，正数从当前值二次缓出，不阻塞。例 `se vol rain 0 2` |
| Voice | `voice play <id> [once\|loop]` | 播放角色语音。默认沿用语音通道的方式，初始单次。显式 once 或 loop 同时改变后续语音的默认方式。旧稿 voice set 仍可读取。Auto 与离线导出仅等待非循环语音结束，循环语音不阻塞推进。已播语音可在对话记录中重播 |
| Voice | `voice stop` / `voice pause` / `voice vol <0..1>` | 停止、暂停或调整语音音量 |

**0.4.2 音效兼容变化**　`se mode rain loop` 现在设置 rain，不再播放名为 mode 的音效。缺少方式、方式非法或多写参数时报错并跳过。`se mode`、`se mode once`、`se mode loop` 和带引号的素材名仍按旧义播放。指定同名素材可写 `se play mode once`。`se rain` 和 `se set rain` 仍按单次播放。`se loop rain` 立即循环起播，`se once rain` 仅取消当前实例的循环，无参 loop 和 once 操作最后使用的通道。

从指定行试播或导出会恢复在播循环和暂停状态。明确等待计入播放位置，暂停时进度不变。无法确定停留时长的对白结束后，在播循环从新一轮开始。历史单次音效不会自动补播。

实时播放与离线混音都会乘以该曲官方 `Volume`（如 ID `23` 为 `0.85`，`999` 为 `0`）。起止增益同为零时跳过等待，切入静音曲前仍会淡出有声旧曲。

**官方 BGM ID**。数字 ID 从随包官方表按行取值，同一文件可有多个 ID 和不同的循环区间。例如 `bgm 34` 全曲循环，`bgm 10034` 播放同一个 `Theme_34` 文件并在 `44.35s` 至 `107.5s` 之间循环。文件名及 `load bgm` 声明的别名沿用按文件名的循环表。若脚本已声明同名数字别名，优先解析该别名。纯数字的自定义文件名也可带扩展名使用。

`bgm set`、`bgm play <id>`、`bgm crossfade` 和带目标的 `bgm loop` 均可使用官方 ID。`bgm loop 10034 reset` 恢复该 ID 的官方区间，`bgm stop fade 1` 将当前 BGM 淡出并停止。未知官方 ID 会报告对应的剧本源行并跳过该条指令。

例如 `bgm loop song 0 10` 会让 `song` 在 0 至 10 秒之间循环。随后写 `bgm loop song default` 即可撤销这条覆盖，素材库中的设置保持不变。当前曲会重新启用循环并尽量保留进度，已达新终点则回到新起点。暂停或停止时不会自动起播。指定其他曲目不会切歌。

旧稿中的 `bgm loop off` 和 `bgm loop reset` 只清除当前区间，不改具名设置。`bgm once` 后只清除区间不会重新启用循环，可再写 `bgm loop`。只写 `bgm loop song` 不改变设置。

从 0.4.2 起，以前被忽略的完整四词 `bgm loop song full` 开始生效，未知官方数字 ID 可能报错，已声明的数字别名优先。曲名或别名仍可叫 `full`。仅写 `bgm loop full`、给末词加引号、改用大写或追加参数均不会启用新模式。保留旧 `off`，不自动替换。

**工作区个人循环**。KeiEditor 将 `Data/Bgm/` 的个人设置写入 `Extra/custom_meta.json`。多 ID 曲目先按 `dataBgmById` 的「ID/含扩展名的相对路径」查找，单 ID、无 ID 和旧设置按 `dataBgm` 中的相对路径读取。文件名及别名使用文件名表指定的默认 ID，例如 `Theme_34` 对应 34，单独保存 10034 不影响 34。选择「全部 ID」再保存才统一修改。首次分开保存时，其他 ID 保留原来的文件级设置。

个人区间在试听、播放与导出中到达终点后直接回到起点，各 ID 音量不变。剧本显式指定的循环优先。带目标的 `reset` 恢复对应表值，不删除个人设置。编辑器中设为全曲会保留个人覆盖。点「恢复官方循环」并保存才会移除所选项的个人设置，恢复全部时各 ID 使用各自的表值。

**语音路径规则**：语音文件按角色存放于 `Data/Voice/<folder>/`（例如 `Data/Voice/JP_Aris/Aris_MemorialLobby_1.ogg`）。在 `load voice` 或 `voice=` 修饰符中填写相对 `Data/Voice/` 的路径（如 `JP_Aris/Aris_MemorialLobby_1.ogg`）。

### 8.2 L2D 记忆大厅 (`l2d`) 与动态背景 (`bg spine`)

进入 L2D 时的引擎自动行为：
大厅自动配乐、`l2d bind` 和 `bgm=` 均使用 Memory 模式，包括 `Extra/Bgm/` 自定义曲目。旧曲从当前音量淡出 `0.5s` 并停轨，再从头播放新曲，同曲也重播。没有有效循环区间时，新曲从零线性淡入 `0.5s`。已有有效区间时直接起播。`Data/Bgm/` 的个人全曲设置算作显式覆盖，`Extra/Bgm/` 从头到尾的全曲设置按无区间处理。个人区间下限为 `0.05s`，与剧本区间下限分开。纯背景 `bg` 模式不触发自动配乐。

1. `l2d show` 自动瞬时隐藏全部在场立绘（等效 `spr hideD all`）。
2. 记忆大厅沿用当前对白模式，默认显示底部渐变对话框。需要沿用旧版记忆大厅的无框对白时，在 `l2d show` 前声明 `text mode frameless`，在该段结束后用 `text mode auto` 恢复默认样式。
3. 若 `Data/L2D/` 下存在同名 `*_timeline.json`（且未传 `nointro` 或 `bg`），自动执行官方多轨入场时间轴（Scene 切入 -> Home 主体 -> 定时 SFX -> Spine Event 对口型语音 -> UI 显隐）；**紧接写 `l2d wait`** 即可等待过场播完（支持点击/空格跳过）。

| 指令语法 | 说明 |
| :--- | :--- |
| `load l2d <id> <Asset_home> [scale] [anim] [bgm=<file>]` | 预加载 L2D 资产并可选绑定专属 BGM |
| `l2d show <id> [hideui] [bg] [intro\|nointro] [withbgm\|nobgm\|bgm=<file>] [withvoice\|novoice\|voice=<paths>] [x y [scale]]` | 显示 L2D；传 `bg` 作为纯动态背景（跳过过场/BGM/语音） |
| `l2d wait` | **阻塞**等待当前 L2D 入场 Timeline 完成 |
| `l2d skip [id]` | 立即跳过当前 L2D 过场并切至 `Idle_01` |
| `l2d start <id> [hideui] [withvoice\|novoice\|voice=<paths>]` | 重新播放入场 Timeline / `Start_Idle_01` |
| `l2d talk [id] <slot_or_anim> [loop\|once] [withvoice\|novoice\|voice=<paths>] [part=<n>]` | **核心对口型指令**：同步播放 `Talk_<slot>_M`（Track 0 身体）+ `Talk_<slot>_A`（Track 1 面部）与对应 `MemorialLobby` 分段语音，结束后 `0.8s` 平滑回到 `Idle_01`；支持 `01` 或 `01-1`（指定分段），活跃 `id` 可省略 |
| `l2d pat [id] <slot_or_anim>` | 播放摸头互动动画（自动保留 Track 0 `Idle_01` 呼吸，并将 `Pat_01_M/A` 叠加至 Track 1/2 柔和循环摆动，绝不卡死立绘，绝不误触对话语音） |
| 轨道编号 | 立绘和大厅均使用非负整数（0～2147483647）。旧稿中的 `track=N` 和大于 4 的裸大厅编号现在会实际生效。大厅保留原互动规则，主轨循环播放非待机的 Look、Pat 或不超过 0.15 秒的短片时改在轨道 1 叠加。 |
| `l2d anim [id] <anim_name> [loop\|once] [track=N]` | 默认主轨 0 循环。单次播放时主轨结束回待机，叠加轨结束淡出。可用裸编号。单独裸 `0` 仍为主轨单次，`track=0` 仅指定主轨。 |
| `l2d idle [id]` / `l2d trackclear <id> [track]` | `0.8s` 平滑回到 `Idle_01` / 省略编号时清除所有互动及自定义叠加轨，保留主轨和待机同步动画。填写编号只清指定轨，0 为主轨。 |
| `l2d skin <id> <skin_name>` / `l2d move <id> <x> <y> [sec=0.5]` / `l2d scale <id> <scale> [sec=0.5]` | 切换皮肤、位移或缩放 L2D |
| `l2d bind <id> <bgm_file>` / `l2d unbind <id>` | 绑定或解绑 L2D 专属 BGM |
| `l2d bindvoice <id> <slot> <voice_spec>` / `l2d unbindvoice <id> [slot]` | 绑定或清除 `Talk` 槽位语音（多段以 `+` 连接） |
| `l2d autobgm on\|off` / `l2d autovoice on\|off` | 开关自动 BGM 映射与自动 MemorialLobby 语音匹配（默认 `on`） |
| `l2d hide [id] [keepbgm\|restorebgm\|stopbgm] [keepvoice]` | 退出 L2D（默认保留 BGM、停止 L2D 语音；推荐切回日常时传 `restorebgm`） |
| `l2d clear [keepbgm\|restorebgm\|stopbgm] [keepvoice]` | 隐藏并重置全部 L2D 实例 |
| `bg spine show <id> [anim\|intro] [loop\|once]` / `bg spine anim <id> <anim>` / `bg spine hide [id]` | 控制由 `load spinebg` 预加载的动态背景 |

### 8.3 `*_timeline.json` 与 `Talk_01..05` + `MemorialLobby` 语音同步范式

标准记忆大厅 L2D（如 `Aris_home`）通常包含 `Start_Idle_01`、`Idle_01`、`Talk_01_A/M` 至 `Talk_05_A/M` 与 `Pat_01_A/M`，并配有 `*_timeline.json` 及 `Data/Voice/JP_<Char>/<Char>_MemorialLobby_*.ogg`。

> **L2D 口型同步硬性规范**：在记忆大厅 L2D 期间，**仅由 `l2d talk` 原生对口型轨触发对应 `MemorialLobby` 语音**；严禁在闭口姿态的 `l2d pat`、`Look_01_M` 或 `l2d idle` 上叠加外部 `voice play`，避免出现“有配音但角色嘴唇静止”的穿帮。摸头与凝视互动应使用旁白、环境音或 UI 音效承接。

标准写法如下：

```text
load l2d aris_home Aris_home bgm=Theme_67.ogg
char aris "爱丽丝" "游戏开发部" spr=aris_spr
load end

auto default
text mode box

// 1) 触发官方多轨 Timeline 入场过场并等待其结束
l2d show aris_home
l2d wait

// 2) Talk_01..05 自动同步身体+面部双轨动画与 MemorialLobby 分段语音
l2d talk aris_home 01
aris: "爱丽丝不认为基沃托斯没有魔法。"

l2d talk aris_home 02
aris: "魔法是存在的。因为，老师现在让爱丽丝感到了幸福。"

// 3) 摸头互动（Track 1/2 叠加于 Idle_01 呼吸之上，仅用旁白不叠外部语音）与回归待机
l2d pat aris_home 01
"轻轻抚摸了爱丽丝的头发。"
l2d idle aris_home

// 4) 退出 L2D 并恢复此前 BGM
l2d hide aris_home restorebgm
```

---

## 9. 官方时长与缓动速查表

| 功能模块 | 官方时长 | 缓动曲线 | 是否阻塞 |
| :--- | ---: | :--- | :--- |
| `spr show <id>` / `spr hide <id>` | `0.700s` / `0.700s` | SmoothStep | 非阻塞 |
| `spr al <id>` / `ar` / `dl` / `dr` | `0.600s` | EaseOutQuad | 非阻塞 |
| `spr close <id>` / `back`（基础倍率 × 自定义倍率 × `1.4`、Y 偏移 `-195 px` / 取消特写） | `0.000s` | 瞬时 | 非阻塞 |
| `Jump` / `Shake` / `Hophop` / `Greeting` / `Stiff` | `0.333s` / `0.483s` / `0.650s` / `0.717s` / `0.783s` | Official 60fps | 非阻塞 |
| `FalldownLeft` / `FalldownRight` | `1.783s`（默认保留，显式 Auto 约第 92 帧隐藏） | Official 60fps | 非阻塞 |
| 20 种官方情绪气泡 | `1.033s` – `2.833s` | Official 60fps | 非阻塞 |
| `bg set`（省略时长） | `0.000s` | 瞬时 | 非阻塞 |
| `bg fade` / `bg reveal` / `bg show` / `bg hide` | `0.500s` | Linear | 非阻塞 |
| `bg shakeX 0 0 0` / `bg shakeY 0 0 0` | `0.600s` | 8-key Hermite | 非阻塞 |
| `bg scale/scroll/reset`、`cam`、`curtain` | `1.000s` | Linear | 非阻塞 |
| `filter` / `filter bg`（常驻滤镜） | `0.000s`（瞬时） | `>0` 时 SmoothStep | 非阻塞 |
| `transition` 单段 / 完整转场（以下特例除外） | `1.000s` / `2.000s` | Hermite Smooth | 非阻塞 |
| `transition CircleTransition`（完整） / `HorSwipe_M`、`HorSwipe_M_In`、`HorSwipe_M_Out` | `3.000s` / `1.500s` | 按效果曲线播放 | 非阻塞，裸名 `HorSwipe_M` 等同单段 `_In`（mode 100，揭开），`_Out` 合拢后保持遮罩 |
| `label` 地点牌 | `3.500s` | TweenAlpha | 非阻塞 |
| `banner` / `banner2`（`UIAni_Scenario_Title`） | `3.000s`，有后续指令时再淡出 `0.500s` | Official 60fps | 动画结束自动推进（含手动模式） |
| `nextepisode`（`UIAni_Scenario_NextEpisode`） | `3.350s` | Official 60fps | 自动推进（可点击跳过） |
| `stm smooth` / `st fadeout` | `2.000s` / `2.000s` | EaseOutQuad | `stm` 默认等待推进，支持 `next=now` 和 `next=done` |
| `bgm set` 切歌旧曲自动淡出 | `0.500s` | Linear | 旧曲停止后起播新曲，剧情可继续执行 |
| `l2d talk` 结束回 `Idle_01` | `0.800s` | Spine Mix | 非阻塞 |
| `auto`（`long` / `default` / `short` / `veryshort`） | `3.0s` / `1.5s` / `0.75s` / `0.375s` | Timer | 自动推进 |
| `end continue` / `end finish` | `3.000s` / 默认 `4.167s`（主体 `3.667s`；`extended` `6.300s`，主体 `5.800s`） | Official Sequence | 同分支紧接 `end clear` 则续播，否则结束播放 |

---

## 10. 命令行启动参数速查

`ArisStudio.exe` 支持以下命令行参数（适用于从外部编辑器启动、定向跳行预览或离线视频导出）：

| 参数 | 说明 |
| :--- | :--- |
| `--script <name_or_path>` | 启动后自动加载并播放指定剧本（`0Txt/` 下脚本名或完整路径），启动首帧自动隐藏 `Run` 管理面板 |
| `--line <N>` | 配合 `--script` 从指定 1-based 源码行开始回放前置舞台状态并播放。从立绘定位、移动或等待行起播、试播或导出时，恢复当前路径仍有效的上一句对白，不重新打字、发声或写入对白记录。保留 `text hide` 与 `ui hide text` 的区别 |
| `--target <label>` | 配合 `--script` 跳转至指定 `target <label>` 开始播放 |
| `--auto` | 启动后自动开启 Auto 播放模式 |
| `--user-name <value>` | 本次启动使用的玩家姓名（`[USERNAME]`） |
| `--user-callname <value>` | 本次启动使用的学生称呼（`[CALLNAME]`） |
| `--preview-port <port>` | 端口范围 `1024–65535`，开启本地 HTTP 热预览桥（`GET /health`、`POST /preview`，内置 `127.0.0.1` / `Origin` 防护与 4MB 请求上限），启动首帧自动隐藏 `Run` 管理面板 |
| `--preview-token <token>` | 可选本地预览桥鉴权令牌（亦支持环境变量 `ARIS_PREVIEW_TOKEN`），开启后请求需携带 `X-Preview-Token` 或 `Authorization: Bearer <token>` |
| `--export-config <json_path>` | 优先于常规剧本启动与热预览，启动离线视频导出流程（锁定输入与浮层，结合外部 FFmpeg 定帧渲染并混音封装 MP4），配置结构见下表 |
| `-screen-width <W> -screen-height <H> -screen-fullscreen <0\|1>` | Unity 标准窗口分辨率与全屏控制参数 |

`--script`、`--line`、`--target`、`--preview-port`、`--preview-token`、`--export-config` 也支持单短横线和 `=值` 写法，`--auto` 也可写成 `-auto`。姓名与称呼参数仅支持双短横线加空格分值，例如 `ArisStudio.exe --script merryXmas --user-name "小夏" --user-callname "老师"`。

`POST /preview` 可选传入字符串 `userName` 和 `userCallName`。每项按剧本 `user` 指令、当前预览请求或导出配置、命令行、本地设置、内置默认值（`Sensei` / `老师`）的顺序取值。请求或配置字段留空或缺省时跳过该项覆盖。只有在播放器的文本设置页编辑称呼才会保存到本地，留空提交或点击「恢复默认」会恢复内置默认值。

### 10.1 `--export-config` JSON 配置字段

| 字段 | 类型 | 默认值 | 说明 |
| :--- | :--- | :--- | :--- |
| `scriptPath` | `string` | 必填 | 待导出的剧本文本路径（UTF-8） |
| `userName` / `userCallName` | `string` | 未设置 | 仅本次导出使用的玩家姓名和学生称呼，可分别指定 |
| `outputPath` | `string` | 必填 | 最终视频输出路径（仅支持 `.mp4` / `.mkv` / `.mov`） |
| `statusPath` | `string` | 必填 | 实时写入导出进度 JSON（无 BOM UTF-8）的状态文件路径，父目录不存在时自动创建 |
| `ffmpegPath` | `string` | 必填 | 外部 `ffmpeg.exe` 可执行文件路径 |
| `width` / `height` | `int` | `1920` / `1080` | 离屏渲染输出分辨率 |
| `fps` | `int` | `60` | 虚拟固定帧率（`30` 或 `60`） |
| `videoCodec` | `string` | `"h264"` | 编码器：`h264`（`libx264`）或 `h265`（`libx265`） |
| `crf` / `preset` | `int` / `string` | `18` / `"medium"` | FFmpeg 恒定画质参数与编码速度预设 |
| `audioBitrateKbps` | `int` | `192` | 离线混音后 AAC 音频码率（kbps） |
| `autoSeconds` | `float` | `1.5` | 句间自动推进停顿秒数 |
| `choiceDelaySeconds` | `float` | `0` | 省略或 0 时，普通分支按选项数 × 2.0 秒等待。正数覆盖总时长（限制为 0.2–10 秒），不影响提问 |
| `choices` | `int[]` | `null` | 按出现顺序回退使用的分支选项序号（1-based） |
| `choiceLines` / `choiceOptions` | `int[]` | `null` | 按 1-based 源码行号精确映射每个分支点的目标选项序号 |
| `tailSeconds` | `float` | `4.3` | 结尾收尾留白秒数（遇 `end` 指令时自动对齐完整片尾动画） |
| `startLine` | `int` | `0` | 导出起点（1-based 行号，`0` 表示从头导出） |
| `hideUiMenu` | `bool` | `false` | 是否隐藏右上角 `AUTO` / `MENU` 按钮 |
| `showChoiceCountdown` | `bool` | `false` | 是否在普通分支选项停留期间渲染官方 Auto 环形倒计时条（按虚拟帧进度同步推进） |
| `maxDurationSeconds` | `int` | `1800` | 导出时长保护上限（秒） |
