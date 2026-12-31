# M.U.G.E.N Master-Tool (MMT)

[日本語](#日本語) | [English](#english) | [简体中文](#简体中文)

## 日本語

WinMUGEN 2002.04.14 のキャラを作る・直す・試すためのWindows用ツールです。今の版は **Ver0.5** です。

![MMT](src/Workbench.App/manual/img/ja_spr.png)

### できること

- 新しいキャラを一から作成
- 定義、演出、ステート、コマンドの編集
- スプライト (SFF)、パレット (ACT)、アニメ (AIR)、音声 (SND) の編集
- 対戦の設定、クイックVS、連続対戦
- 試合のデバッグ、記録、リプレイ
- MUGENが落ちた時のエラー解析

### 使い方

1. [Releases](../../releases) から `MMT-…-portable.zip` を入手し、書き込める場所に展開します。
2. `MMT.exe` を起動し、言語を選び、利用規約を読みます。
3. お手持ちの `Winmugen.exe` を選びます。MUGEN本体は入っていません。

64ビット版のWindowsで動きます (Windows 11で確認)。.NETのインストールは不要です。設定や記録は `MMT.exe` の横の `data` フォルダーに入ります。詳しくは「ヘルプ」→「取扱説明書」で。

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

A Windows tool for making, fixing and testing WinMUGEN 2002.04.14 characters. The current version is **Ver0.5**.

![MMT](src/Workbench.App/manual/img/en_spr.png)

### Features

- Create a new character from nothing
- Edit definitions, effects, states and commands
- Edit sprites (SFF), palettes (ACT), animations (AIR) and sounds (SND)
- Match setup, Quick VS and consecutive matches
- Match debugging, recording and replay
- Error analysis when MUGEN crashes

### How to use

1. Get `MMT-…-portable.zip` from [Releases](../../releases) and extract it to a writable folder.
2. Start `MMT.exe`, choose a language and read the terms of use.
3. Choose your own `Winmugen.exe`. MUGEN itself is not included.

Runs on 64-bit Windows (checked on Windows 11). No .NET installation is needed. Settings and recordings are kept in the `data` folder next to `MMT.exe`. See Help in the menu for the manual.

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

用于制作、修改和测试 WinMUGEN 2002.04.14 角色的 Windows 工具。当前版本为 **Ver0.5**。

![MMT](src/Workbench.App/manual/img/zh-Hans_spr.png)

### 功能

- 从零开始新建角色
- 编辑定义、演出、状态和指令
- 编辑精灵图 (SFF)、调色板 (ACT)、动画 (AIR) 和声音 (SND)
- 对战设置、快速对战和连续对战
- 对战的调试、记录和回放
- MUGEN 崩溃时的错误分析

### 使用方法

1. 从 [Releases](../../releases) 下载 `MMT-…-portable.zip`，解压到可写入的文件夹。
2. 启动 `MMT.exe`，选择语言并阅读使用条款。
3. 选择您自己的 `Winmugen.exe`。本工具不包含 MUGEN 本体。

可在 64 位 Windows 上运行（已在 Windows 11 上确认），无需安装 .NET。设置和记录保存在 `MMT.exe` 旁边的 `data` 文件夹中。说明书请见菜单中的“帮助”。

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
