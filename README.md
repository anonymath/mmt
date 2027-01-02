# M.U.G.E.N Master-Tool (MMT)

[日本語](#日本語) | [English](#english) | [简体中文](#简体中文)

## 日本語

M.U.G.E.N (WinMUGEN 2002.04.14、1.1b1) と IKEMEN GO のキャラを作る・直す・試すためのWindows用ツールです。今の版は **Ver0.85** です。

![MMT](src/Workbench.App/manual/img/ja_spr.png)

### できること

- 新しいキャラを一から作成
- 定義、OP＆ED、ステート (CNS、ZSS)、コマンドの編集
- スプライト (SFF)、パレット (ACT)、アニメ (AIR)、音声 (SND) の編集
- 対戦の設定、クイックVS、連続対戦
- キャラセレクト画面の整理
- 試合のデバッグ、記録、リプレイ
- MUGENが落ちた時のエラー解析

### 使い方

1. [Releases](../../releases) から `MMT-…-portable.zip` を入手し、書き込める場所に展開します。
2. `MMT.exe` を起動し、言語を選び、利用規約を読みます。
3. お手持ちの `Winmugen.exe`、`mugen.exe` (1.1b1)、`Ikemen_GO.exe` のどれかを選びます。MUGEN本体は入っていません。

すべての機能を使えるのはWinMUGENです。1.1b1とIKEMEN GOでは、再現式の記録が使えません。詳しくは取扱説明書の「本体ごとの違い」で。

64ビット版のWindowsで動きます (Windows 11で確認)。.NETのインストールは不要です。設定や記録は `MMT.exe` の横の `data` フォルダーに入ります。詳しくは「ヘルプ」→「取扱説明書」で。

### 更新履歴

#### Ver0.85での変更点

追加したもの

- デバッグに「キャラセレクト画面を整理する」。マスへ引いて登録、並べ替え、空きにする、ステージ・音楽・オーダーの設定、フォルダー単位か全キャラの自動登録ができます。保存する前の `select.def` はバックアップに残ります
- デバッグから `mugen.cfg` (IKEMEN GOでは `main.lua`) を開くボタン
- スプライトのルーペに、範囲の指定と拡大率の変更
- スプライトとアニメのグリッド線
- 変数やヘルパーの使用場所の一覧
- 音声のループとPanの試し聞き、前後の無音の切りつめ、音の高低 (freqmul) の変換
- 欄の並びを最初に戻すボタン

変えたもの

- スプライトのツール、レイヤー、ルーペを独立した欄に
- スプライトとアニメの一覧を表にし、番号や軸をその場で書き換えられるように。一覧の小さい絵はなくしました
- 欄は左ボタンで移動、右ボタンで結合するように
- 「演出」を「OP＆ED」に改名し、音声の隣に
- デバッグとリプレイを上のバーの右端に。「MUGENを起動」などは「試合」メニューに移しました

直したもの

- `select.def` がUTF-8の時、日本語の名前のフォルダーのキャラが登録済みと見なされない

#### Ver0.8での変更点

追加したもの

- M.U.G.E.N 1.1b1 と IKEMEN GO (v1.0.0で確認) に対応。値の表示、一時停止と1F進める、録画式の記録と音付きのリプレイ、エラーの場所の特定ができます
- SFF第2版の読み込み、編集、保存
- IKEMEN GOのZSSの編集 (色分け、入力の候補、点検)
- 選んだ本体に合わせて、使えるステートコントローラーとトリガー、エラーの条件が切り替わるように
- アニメと音声のラベル。アニメのラベルはAIRの注釈に、音声のラベルはMMTの設定に残ります
- アニメの判定枠の右クリックメニュー

変えたもの

- アニメの「合成」を「透過」に改名し、独立した欄に
- アニメのコマの一覧に枠線と見出しを付け、時間、判定の数、透過がわかるように
- 1.1b1 と IKEMEN GO では、使えない記録方式「再現式」を選べないように
- 取扱説明書に「本体ごとの違い」を追加 (リプレイの違いなど)

直したもの

- 「新しいキャラを作る」で作ったキャラが、ジャンプで固まる。Ver0.5で作ったキャラは、AIRの `[Begin Action 40]` の最後の行の時間 `-1` を `3` にすると直ります
- 長い吹き出しが画面からはみ出す
- 再現式で記録している間、MUGENの動きが時々重くなる

#### Ver0.5での変更点

- 最初の公開版

### 利用規約

- 使用は自己責任でお願いします。このツールを使ったことによるパソコンやデータの破損について、製作者は一切の責任を持ちません。
- 偽物がインストールされるのを防ぐため、このツールの再頒布はご遠慮ください。
- 複製して機能を追加したものなど、手を加えたものの配布は許可します。その場合は、製作者として、私ではなくそれを作った人の名前を明記し、自己責任で配布してください。

この規約は、MMTのうち製作者が作った部分のものです。同梱しているほかの人のソフトウェアには、それぞれのライセンスが適用されます (package/THIRD-PARTY-NOTICES.txt)。

### 製作者

製作者: anonymath  
連絡先: X の コンコン [@Unknown37564](https://x.com/Unknown37564)  
製作者は日本人です。英語と中国語の文章はAIに作らせたものなので、正確さは保証しません。

画面の例の Kung Fu Man は Elecbyte の作品です (Creative Commons 非営利)。

### ソースからの作り方

.NET 10 SDK が要ります。

```powershell
dotnet build src/Workbench.App -c Release
```

## English

A Windows tool for making, fixing and testing characters for M.U.G.E.N (WinMUGEN 2002.04.14 and 1.1b1) and IKEMEN GO. The current version is **Ver0.85**.

![MMT](src/Workbench.App/manual/img/en_spr.png)

### Features

- Create a new character from nothing
- Edit definitions, OP & ED, states (CNS, ZSS) and commands
- Edit sprites (SFF), palettes (ACT), animations (AIR) and sounds (SND)
- Match setup, Quick VS and consecutive matches
- Organize the character select screen
- Match debugging, recording and replay
- Error analysis when MUGEN crashes

### How to use

1. Get `MMT-…-portable.zip` from [Releases](../../releases) and extract it to a writable folder.
2. Start `MMT.exe`, choose a language and read the terms of use.
3. Choose your own `Winmugen.exe`, `mugen.exe` (1.1b1) or `Ikemen_GO.exe`. MUGEN itself is not included.

Every feature works with WinMUGEN. With 1.1b1 and IKEMEN GO, reconstruction recording is not available. See Differences between engines in the manual.

Runs on 64-bit Windows (checked on Windows 11). No .NET installation is needed. Settings and recordings are kept in the `data` folder next to `MMT.exe`. See Help in the menu for the manual.

### Changes

#### Changes in Ver0.85

Added

- Organize the character select screen, on the Debug screen: register by dragging onto cells, reorder, empty cells, set stage, music and order, and add characters automatically by folder or all at once. The previous `select.def` is kept in the backups
- A button on the Debug screen that opens `mugen.cfg` (`main.lua` for IKEMEN GO)
- The sprite magnifier can stay on an area you pick, and its magnification can be changed
- Grid lines for sprites and animations
- A list of the places where variables and helpers are used
- Sounds: loop and pan preview, trimming silence at both ends, and pitch (freqmul) conversion
- A button that resets the panel layout

Changed

- Sprite tools, layers and the magnifier are now separate panels
- The sprite and animation lists are now tables, and numbers and axes can be edited in place. The small pictures in the lists were removed
- Drag panels with the left button to move them, and with the right button to join them
- Scenes is now called OP & ED and sits next to Sounds
- Debug and Replay are at the right end of the top bar. Launch M.U.G.E.N and similar buttons moved to the Match menu

Fixed

- With a UTF-8 `select.def`, characters in folders with Japanese names were not recognized as registered

#### Changes in Ver0.8

Added

- Support for M.U.G.E.N 1.1b1 and IKEMEN GO (tested with v1.0.0): values, pause and frame step, video recording, replay with sound, and locating errors
- Opening, editing and saving SFF v2
- Editing IKEMEN GO ZSS code (colors, suggestions and checks)
- Available state controllers, triggers and error conditions now follow the engine you choose
- Labels for animations and sounds. Animation labels are kept as comments in the AIR file, and sound labels in MMT's settings
- A right-click menu for collision boxes in animations

Changed

- Blending in animations is now called Transparency and has its own panel
- The frame list has grid lines and headings, and shows the time, the number of boxes and the transparency
- Reconstruction recording, which does not work with 1.1b1 and IKEMEN GO, can no longer be chosen with them
- The manual has a new section, Differences between engines, including replay

Fixed

- Characters made with Create a new character froze when jumping. For a character made with Ver0.5, change the time `-1` in the last line of `[Begin Action 40]` in the AIR file to `3`
- Long tooltips ran off the screen
- M.U.G.E.N slowed down at times during reconstruction recording

#### Changes in Ver0.5

- First public release

### Terms of use

- Use this tool at your own risk. The author accepts no responsibility for any damage to your computer or data resulting from its use.
- To prevent people from installing fake copies, please do not redistribute this tool.
- You may distribute modified versions, such as a copy with added features. In that case, clearly name the person who made it, not me, as the author, and distribute it at your own risk.

These terms cover the parts of MMT made by its author. Bundled third-party software is under its own licenses (package/THIRD-PARTY-NOTICES.txt).

### Author

Author: anonymath  
Contact: コンコン [@Unknown37564](https://x.com/Unknown37564) on X  
The author is Japanese. The English and Chinese text was produced by AI, and its accuracy is not guaranteed.

Kung Fu Man, shown in the screenshots, is by Elecbyte (Creative Commons, non-commercial).

### Building from source

Requires the .NET 10 SDK.

```powershell
dotnet build src/Workbench.App -c Release
```

## 简体中文

用于制作、修改和测试 M.U.G.E.N（WinMUGEN 2002.04.14、1.1b1）和 IKEMEN GO 角色的 Windows 工具。当前版本为 **Ver0.85**。

![MMT](src/Workbench.App/manual/img/zh-Hans_spr.png)

### 功能

- 从零开始新建角色
- 编辑定义、OP＆ED、状态（CNS、ZSS）和指令
- 编辑精灵图 (SFF)、调色板 (ACT)、动画 (AIR) 和声音 (SND)
- 对战设置、快速对战和连续对战
- 整理角色选择画面
- 对战的调试、记录和回放
- MUGEN 崩溃时的错误分析

### 使用方法

1. 从 [Releases](../../releases) 下载 `MMT-…-portable.zip`，解压到可写入的文件夹。
2. 启动 `MMT.exe`，选择语言并阅读使用条款。
3. 选择您自己的 `Winmugen.exe`、`mugen.exe`（1.1b1）或 `Ikemen_GO.exe`。本工具不包含 MUGEN 本体。

只有 WinMUGEN 可以使用所有功能。1.1b1 和 IKEMEN GO 不能使用重现式录制。详情请见说明书的“各本体的差异”。

可在 64 位 Windows 上运行（已在 Windows 11 上确认），无需安装 .NET。设置和记录保存在 `MMT.exe` 旁边的 `data` 文件夹中。说明书请见菜单中的“帮助”。

### 更新记录

#### Ver0.85 的更改

新增

- 调试画面新增“整理角色选择画面”：可拖动到格子登记、排序、清空，设置场景、音乐和顺序，并可按文件夹或全部角色自动登记。保存前的 `select.def` 会保留在备份中
- 在调试画面打开 `mugen.cfg`（IKEMEN GO 为 `main.lua`）的按钮
- 精灵图的放大镜可以指定范围并更改倍率
- 精灵图和动画的网格线
- 变量和 Helper 的使用位置列表
- 声音的循环和 Pan 试听、裁剪前后的静音、音高 (freqmul) 转换
- 还原面板布局的按钮

更改

- 精灵图的工具、叠加和放大镜成为独立的面板
- 精灵图和动画的列表改为表格，可以直接修改编号和轴。列表中的小图已取消
- 用左键拖动移动面板，用右键拖动合并面板
- “剧情”改名为“OP＆ED”，并移到声音旁边
- 调试和回放移到上方栏的最右边。“启动 M.U.G.E.N”等移到“对战”菜单

修复

- `select.def` 为 UTF-8 时，日文名称文件夹中的角色不会被识别为已登记

#### Ver0.8 的更改

新增

- 支持 M.U.G.E.N 1.1b1 和 IKEMEN GO（已在 v1.0.0 上确认）：数值显示、暂停与逐帧前进、录像式录制与带声音的回放、错误定位
- 读取、编辑和保存 SFF 第 2 版
- 编辑 IKEMEN GO 的 ZSS（着色、输入候选、检查）
- 可用的状态控制器、触发器和错误条件会随所选本体切换
- 动画和声音的标签。动画的标签保存为 AIR 的注释，声音的标签保存在 MMT 的设置中
- 动画判定框的右键菜单

更改

- 动画的“合成”改名为“半透明”，并成为独立的面板
- 动画的帧列表增加了边框和标题，可以看清时间、判定框数量和半透明
- 使用 1.1b1 和 IKEMEN GO 时，不能再选择无法使用的“重现式”录制
- 说明书新增“各本体的差异”（包括回放的差异）

修复

- 用“新建角色”制作的角色在跳跃时卡住。用 Ver0.5 制作的角色，把 AIR 中 `[Begin Action 40]` 最后一行的时间 `-1` 改为 `3` 即可修复
- 较长的提示会超出画面
- 使用重现式录制时，M.U.G.E.N 有时会变慢

#### Ver0.5 的更改

- 首个公开版本

### 使用条款

- 请自行承担使用风险。因使用本工具造成的电脑或数据损坏，作者概不负责。
- 为防止他人安装假冒版本，请不要再分发本工具。
- 允许分发经过修改的版本，例如复制后添加了功能的版本。此时，请写明制作该版本的人的名字，而不是我的名字，并自行承担责任。

本条款适用于 MMT 中由作者制作的部分。随附的第三方软件适用各自的许可证 (package/THIRD-PARTY-NOTICES.txt)。

### 作者

作者：anonymath  
联系方式：X 的 コンコン [@Unknown37564](https://x.com/Unknown37564)  
作者是日本人。英文和中文由 AI 制作，不保证准确性。

截图中的 Kung Fu Man 是 Elecbyte 的作品（Creative Commons 非商业性使用）。

### 从源代码构建

需要 .NET 10 SDK。

```powershell
dotnet build src/Workbench.App -c Release
```
