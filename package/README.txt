M.U.G.E.N Master-Tool (MMT) ポータブル版 / Portable version / 便携版
============================================================

[日本語]
■ 使い方
  1. zipを展開します。デスクトップなど、書き込める場所に置いてください。
     (zipの中から直接起動したり、Program Files に置いたりすると動きません)
  2. MMT.exe を起動し、言語を選びます。
  3. 利用規約を読み、「確認しました」を押します。
  4. 続いて出る画面で、お手持ちの Winmugen.exe、mugen.exe (1.1b1)、Ikemen_GO.exe の
     どれかを選びます。
  使い方の説明は、メニューの「ヘルプ」→「取扱説明書」で開きます (manual\ja.html)。

■ 利用規約
  ・使用は自己責任でお願いします。このツールを使ったことによるパソコンやデータの
    破損について、製作者は一切の責任を持ちません。
  ・偽物がインストールされるのを防ぐため、このツールの再頒布はご遠慮ください。
  ・複製して機能を追加したものなど、手を加えたものの配布は許可します。その場合は、
    製作者として、私ではなくそれを作った人の名前を明記し、自己責任で配布して
    ください。

■ 製作者
  anonymath   連絡先: X の コンコン @Unknown37564
  製作者は日本人です。英語と中国語の文章はAIに作らせたものなので、正確さは
  保証しません。

■ 動作環境
  64ビット版の Windows。Windows 11 で確認しています。
  .NET のインストールは不要です (runtime フォルダーに入っています)。
  MUGEN 本体は入っていません。WinMUGEN 2002.04.14、M.U.G.E.N 1.1b1、
  IKEMEN GO (v1.0.0 で確認) に対応しています。1.1b1 と IKEMEN GO では使えない機能が
  あります。取扱説明書の「本体ごとの違い」を読んでください。

■ データの置き場所
  設定、記録、バックアップは、すべて MMT.exe の横の data フォルダーに入ります。
  AppData やレジストリは使いません。
  消す時は、フォルダーごと削除してください。

■ 起動した時にWindowsの検査や警告が出る場合
  発行元の署名がないため、新しい版を初めて動かす時に、Windowsが中身を
  調べることがあります。終わるまで待ってください。

■ 新しい版にする時
  MMTを終了してから、新しいzipの中身を同じフォルダーに上書きします。
  data フォルダーはzipに入っていないので、設定はそのまま残ります。

■ Ver0.85での変更点
  ・デバッグに「キャラセレクト画面を整理する」と、mugen.cfg (main.lua) を開く
    ボタンを加えました。
  ・スプライトのツール、レイヤー、ルーペを独立した欄にし、ルーペの範囲と拡大率を
    変えられるようにしました。
  ・スプライトとアニメの一覧を、その場で書き換えられる表にしました。
  ・グリッド線、変数の使用場所の一覧、音声の試し聞きと変換を加えました。
  ・欄は左ボタンで移動、右ボタンで結合するようにしました。
  ・「演出」を「OP＆ED」に改名し、上のバーの並びを変えました。
    「MUGENを起動」などは「試合」メニューにあります。

■ Ver0.8での変更点
  ・M.U.G.E.N 1.1b1 と IKEMEN GO、SFF第2版、ZSSに対応しました。
  ・アニメと音声のラベル、判定枠の右クリックメニュー、透過の欄を加えました。
  ・使えない記録方式を選べないようにしました。
  ・新しく作ったキャラがジャンプで固まる不具合を直しました。Ver0.5で作ったキャラは、
    AIRの [Begin Action 40] の最後の行の時間 -1 を 3 にすると直ります。
  ・再現式で記録している間、MUGENの動きが時々重くなるのを直しました。

■ Ver0.5での変更点
  ・最初の公開版です。


[English]
* Getting started
  1. Extract the zip to a folder you can write to, such as the desktop.
     (Do not run it from inside the zip or from Program Files.)
  2. Start MMT.exe and choose a language.
  3. Read the terms of use and press "I have read this".
  4. In the next window, choose your Winmugen.exe, mugen.exe (1.1b1) or
     Ikemen_GO.exe.
  To read the manual, choose Help > Manual in the app (manual\en.html).

* Terms of use
  - Use this tool at your own risk. The author accepts no responsibility for any
    damage to your computer or data resulting from its use.
  - To prevent people from installing fake copies, please do not redistribute
    this tool.
  - You may distribute modified versions, such as a copy with added features. In
    that case, clearly name the person who made it, not me, as the author, and
    distribute it at your own risk.

* Author
  anonymath   Contact: コンコン @Unknown37564 on X
  The author is Japanese. The English and Chinese text was produced by AI, and
  its accuracy is not guaranteed.

* Requirements
  64-bit Windows. Tested on Windows 11.
  .NET does not need to be installed; it is in the runtime folder.
  M.U.G.E.N itself is not included. WinMUGEN 2002.04.14, M.U.G.E.N 1.1b1 and
  IKEMEN GO (tested with v1.0.0) are supported. Some features do not work with
  1.1b1 and IKEMEN GO; see "Differences between engines" in the manual.

* Where data is stored
  Settings, recordings and backups all go in the data folder next to MMT.exe.
  AppData and the registry are not used. To remove MMT, delete the whole folder.

* If Windows scans or warns about MMT at launch
  MMT has no publisher signature, so Windows may check it the first time you
  run a new version. Wait for the check to finish.

* Updating
  Close MMT, then extract the new zip over the same folder. The zip has no
  data folder, so your settings are kept.

* Changes in Ver0.85
  - The Debug screen can organize the character select screen and open
    mugen.cfg (main.lua).
  - Sprite tools, layers and the magnifier are separate panels, and the
    magnifier's area and magnification can be changed.
  - The sprite and animation lists are tables that can be edited in place.
  - Added grid lines, a list of where variables are used, and sound preview and
    conversion.
  - Drag panels with the left button to move them, the right button to join them.
  - Scenes is now called OP & ED, and the top bar was rearranged. Launch
    M.U.G.E.N and similar buttons are in the Match menu.

* Changes in Ver0.8
  - Added support for M.U.G.E.N 1.1b1, IKEMEN GO, SFF v2 and ZSS.
  - Added labels for animations and sounds, a right-click menu for collision
    boxes, and a Transparency panel.
  - Recording methods that do not work can no longer be chosen.
  - Fixed new characters freezing when jumping. For a character made with Ver0.5,
    change the time -1 in the last line of [Begin Action 40] in the AIR to 3.
  - Fixed M.U.G.E.N slowing down at times during reconstruction recording.

* Changes in Ver0.5
  - First public release.


[简体中文]
■ 使用方法
  1. 解压zip，放在桌面等可以写入的位置。
     (请不要直接在zip中运行，也不要放在 Program Files 中)
  2. 启动 MMT.exe，按 Chinese (简体中文)。
  3. 阅读使用条款，按“我已阅读”。
  4. 在接下来的窗口中，选择您自己的 Winmugen.exe、mugen.exe (1.1b1) 或 Ikemen_GO.exe。
  使用说明书可从菜单的“帮助”→“使用说明书”打开 (manual\zh-Hans.html)。

■ 使用条款
  ・请自行承担使用风险。因使用本工具造成的电脑或数据损坏，作者概不负责。
  ・为防止他人安装假冒版本，请不要再分发本工具。
  ・允许分发经过修改的版本，例如复制后添加了功能的版本。此时，请写明制作该版本的人
    的名字，而不是我的名字，并自行承担责任。

■ 作者
  anonymath   联系方式: X 的 コンコン @Unknown37564
  作者是日本人。英文和中文由 AI 制作，不保证准确性。

■ 所需环境
  64 位 Windows。在 Windows 11 上确认过。
  无需安装 .NET (已包含在 runtime 文件夹中)。
  不包含 M.U.G.E.N 本体。支持 WinMUGEN 2002.04.14、M.U.G.E.N 1.1b1 和
  IKEMEN GO (已在 v1.0.0 上确认)。1.1b1 和 IKEMEN GO 有部分功能不能使用，
  请参阅说明书的“各本体的差异”。

■ 数据的保存位置
  设置、录制和备份全部保存在 MMT.exe 旁边的 data 文件夹中。
  不使用 AppData 和注册表。要删除时，请删除整个文件夹。

■ 启动时 Windows 进行检查或发出警告
  由于没有发布者的签名，第一次运行新版本时，Windows 可能会检查其内容。
  请等待检查结束。

■ 更新到新版本
  关闭 MMT 后，把新zip的内容覆盖到同一文件夹。
  zip中没有 data 文件夹，因此设置会保留。

■ Ver0.85 的更改
  ・调试画面可以整理角色选择画面，并可打开 mugen.cfg (main.lua)。
  ・精灵图的工具、叠加和放大镜成为独立的面板，放大镜可以更改范围和倍率。
  ・精灵图和动画的列表改为可以直接修改的表格。
  ・新增网格线、变量使用位置列表、声音的试听和转换。
  ・用左键拖动移动面板，用右键拖动合并面板。
  ・“剧情”改名为“OP＆ED”，并调整了上方栏的顺序。“启动 M.U.G.E.N”等在“对战”菜单中。

■ Ver0.8 的更改
  ・支持 M.U.G.E.N 1.1b1、IKEMEN GO、SFF 第 2 版和 ZSS。
  ・新增动画和声音的标签、判定框的右键菜单、半透明面板。
  ・不能再选择无法使用的录制方式。
  ・修复了新建的角色在跳跃时卡住的问题。用 Ver0.5 制作的角色，把 AIR 中
    [Begin Action 40] 最后一行的时间 -1 改为 3 即可修复。
  ・修复了使用重现式录制时 M.U.G.E.N 有时变慢的问题。

■ Ver0.5 的更改
  ・首个公开版本。
