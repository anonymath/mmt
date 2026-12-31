M.U.G.E.N Master-Tool (MMT) ポータブル版 / Portable version / 便携版
============================================================

[日本語]
■ 使い方
  1. zipを展開します。デスクトップなど、書き込める場所に置いてください。
     (zipの中から直接起動したり、Program Files に置いたりすると動きません)
  2. MMT.exe を起動し、言語を選びます。
  3. 利用規約を読み、「確認しました」を押します。
  4. 続いて出る画面で、お手持ちの Winmugen.exe を選びます。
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
  MUGEN 本体は入っていません。WinMUGEN 2002.04.14 に対応しています。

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

■ β19で変わったところ
  ・新しいキャラを、何もない所から作れるようにしました。メニューの「ファイル」→
    「新しいキャラを作る…」で、仮の人形のキャラができ、すぐに試合で動きます。
    そこから、絵や技を自分のものに替えていきます。

■ β18で変わったところ
  ・大きい顔の絵 (9000,1) が、pal1〜12の色で化けて見えるキャラがあったのを
    直しました。MUGENのキャラセレクトと同じ、絵が持つ色で見せます。
  ・利用規約と製作者を、初めての起動とヘルプのメニューで読めるようにしました。

■ β17で変わったところ
  ・分離したウインドウを、MMTの窓の外や、別のモニターにも置けるようにしました。
    外に置いたものは、MMTを動かしてもその場所に残ります。
  ・クイックVSと連続対戦は、全員がAIなら、MUGENのWATCHで始まります。
    1人でも「人が操作」にすると、これまでどおりVS MODEです。
  ・クイックVSの最初の設定を、全員AI、カラー1にしました。前の版から使っている
    場合も、最後に選んだ対戦と連続対戦のリストは、1度だけ全員AIに替わります。
    最後に選んだ対戦のP1とP2は、カラーも1になります。

■ β16で変わったところ
  ・試合の記録は、「自動的に記録を開始する」に印を付けない限り、「記録開始」か
    F9 を押すまで始まりません。前の版で「最初から記録」を選んでいた時も、
    印を付け直してください (デバッグの画面と、設定の「試合の記録」にあります)。
  ・記録の方式の名前を、再現式、録画式(試合のみ)、録画式(キャラセレ含む) に
    しました。説明は、名前にマウスを乗せると出ます。
  ・連続対戦は、クイックVSで決めた対戦をリストに足し、その順に戦うようにしました。
    総当たりは、キャラの一覧でまとめて選び、右クリックのメニューから足せます。
  ・連続対戦で、MUGENを毎回起動しなおすかと、全部終わった時にWindowsを
    シャットダウンするかを選べます。
  ・キャラの一覧を、charsの全キャラ、select.def、自分で追加、から選べます。
  ・キャラの一覧で、左で引いて並べ替え、右で引いてまとめて選べます。右クリックで
    リストから削除 (ファイルは消えません) やキャラクターデータを開くこともできます。

■ β15で変わったところ
  ・手前に固定したウインドウは、動かしてもほかの欄にまとまりません。
  ・スプライト、アニメ、コマ、音声の一覧で、押したまま引いて何行も選べます。
  ・アニメと音声の一覧にも、切り取り、コピー、貼り付けなどの右クリックメニューを
    付けました。アニメはいくつも選んで、まとめて直せます。
  ・スプライトの差し込みで色がおかしくなりそうな時に、警告を出します
    (設定の「スプライト」で切り替えられます)。
  ・余白の追加を選びやすくし、今の余白と追加する余白を線で見せるようにしました。
  ・ライトモードとダークモードの切り替えを、右上のボタンに移しました。
  ・設定の「文字コード」を「文字」にし、書体、太さ、大きさを変えられます。

■ β14で変わったところ
  ・録画式に「記録開始した時点から」を足しました。タイトルやキャラセレクトも入り、
    記録を終えるまでを1つの動画で残します。試合の外では、値は空になります。
  ・録画したデータを圧縮するかを、設定の「試合の記録」で選べます (最初は圧縮する)。
  ・圧縮したデータに、MMTの起動中にも切り替えて元のデータを削除するかを選べます
    (最初は切り替えて削除する)。オフなら、次にMMTを起動した時に切り替えます。
  ・設定の「累積データの扱い」の、全部の項目で上限を決められます。

■ β13で変わったところ
  ・簡体字の中国語を選べるようになりました。日本語と英語も今まで通り使えます。
    設定の「言語」で変えられます。取扱説明書も3つの言語で入っています。
  ・試合の記録は、最初は再現式です。
  ・録画式は、MUGENを開いたままでも、記録を終えるとすぐに動画へ変換します。
    今までは、MUGENを閉じるまで、とても大きいまま残っていました。
    動画そのものも、β12の7割ほどの大きさにしました。速く動くコマは少しぼけます。
  ・拡大した再生のバーを、マウスの右ボタンで引いて左右に動かせます。
  ・欄やウインドウを右ボタンで引くと、切り離すだけで、どこにも結合しません。

■ β12で変わったところ
  ・リプレイで、効果音と声が鳴るようになりました (再現式も録画式も)。音量のつまみで
    大きさを変えられます。音が鳴るのは、β12から残した記録です。BGMは入りません。
  ・再生のバーを、マウスのホイールか PageUp・PageDown で拡大、縮小できます。
    キーは、設定の「ショートカット」で変えられます。
  ・再生のバーとボタンが「再生の操作」という欄になり、独立したウインドウにできます。
  ・グラフィックボードで作る録画を、β11の半分ほどの大きさにしました。

■ β11で変わったところ
  ・欄を引いて、ほかの欄の真ん中で離すと、重なってタブになります。ウインドウの
    まま置きたい時は、Ctrlを押しながら離します。
  ・記録の途中で合計が上限を超えそうになると、試合を止めて、続けるかをたずねます。
    設定の「試合の記録」で、たずねないようにもできます。
  ・リプレイを、AVIで保存できます。時間の帯の一番下を引いて区間を選ぶと、そこだけを
    AVIやGIFアニメで保存できます。どちらも音は入りません。
  ・録画式の動画を、グラフィックボードで作れるようになりました。最初は自動で、使えるなら
    使います。変換がずっと速くなりますが、記録の大きさは2～3倍になります。

■ β10で変わったところ
  ・欄の動かし方を変えました。見出しを引くとすぐに切り離されてウインドウになり、
    置きたい所へ近づけると、置いた後の並びがその場で見えます。
    ほかの欄の端で離すと隣に、見出しで離すとタブに、真ん中ならウインドウのまま
    です。引いている途中の Esc で元に戻ります。

■ β9で変わったところ
  ・録画式の映像がきれいになりました。試合中は画面をそのまま残し、終わってから
    裏で動画に変換します。大きさは前とほぼ同じです。前の版の記録も見られます。
  ・再現式で、登録したキャラが多いMUGENだとキャラが映らない不具合を直しました。
    β8までに残した記録も、多くはそのまま見られるようになります。
  ・「表示」に、配置を初期状態に戻す項目を足しました (この画面、すべて)。
  ・設定のタブは「色」が先になりました。

■ β8で変わったところ
  ・スプライト: 90度の回転、余白の追加、大きさの変更、CSVでの書き出しと組み立て。
    「重複を点検」は「SFFを点検」になり、余分なパレットや壊れた絵も探します。
  ・アニメ: 判定をマウスで描けます。何コマ分もまとめて動かす、拡大、回転、
    コピーもできます。
  ・絵の見え方 (軸線、置いた画像、合成) を選び、画像で保存できます。
  ・音声: 波形で切る、2つに分ける、つなげる、小さい形に変換できます。
    波形は、1回押すと印が付き、ダブルクリックで鳴ります。

■ β7で変わったところ
  ・試合の記録を、好きな時に始めて終えられます。デバッグの画面の「記録開始」
    を押すと「記録中」に変わり、もう一度押すと終わります。
  ・始める時と終える時に、MUGENを一時停止して確かめる窓を出します。始める時は
    再現式か録画式かを選べます。窓は設定で出さないようにできます。
  ・記録のキーは、F1から F9 に変わりました。F1 (相手の体力を0にする) は、
    MUGENの元の通りに働きます。
  ・ショートカットを、設定の「ショートカット」で変えられます。


[English]
* Getting started
  1. Extract the zip to a folder you can write to, such as the desktop.
     (Do not run it from inside the zip or from Program Files.)
  2. Start MMT.exe and choose a language.
  3. Read the terms of use and press "I have read this".
  4. In the next window, choose your Winmugen.exe.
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
  M.U.G.E.N itself is not included. WinMUGEN 2002.04.14 is supported.

* Where data is stored
  Settings, recordings and backups all go in the data folder next to MMT.exe.
  AppData and the registry are not used. To remove MMT, delete the whole folder.

* If Windows scans or warns about MMT at launch
  MMT has no publisher signature, so Windows may check it the first time you
  run a new version. Wait for the check to finish.

* Updating
  Close MMT, then extract the new zip over the same folder. The zip has no
  data folder, so your settings are kept.

* New in beta 19
  - You can now create a character from nothing. File > Create a new character...
    makes a placeholder mannequin that works in a match right away. Then replace
    its pictures and moves with your own.

* New in beta 18
  - The large portrait (9000,1) of some characters was shown with the wrong
    colors when pal1-12 were applied. It now uses its own colors, as on
    M.U.G.E.N's character select screen.
  - The terms of use and author are shown on first start and in the Help menu.

* New in beta 17
  - Separate windows can now be placed outside MMT or on another monitor. A window
    placed outside stays where it is when you move MMT.
  - Quick VS and auto matches run in M.U.G.E.N's WATCH mode when every player is
    AI. If a person controls any player, they run in VS MODE as before.
  - Quick VS now starts with every player set to AI and color 1. When you update,
    your last setup and your auto match list are changed to AI once. P1 and P2 of
    your last setup also change to color 1.

* New in beta 16
  - Matches are recorded only after you press Record or F9, unless you turn on
    "Start recording automatically" (in Debug, or under Match recording in
    Settings). If you used "Record from the start" before, turn this on.
  - The recording methods are now called Reconstruction, Video (match only) and
    Video (incl. character select). Point at a name to see what it does.
  - Auto matches now play a list of matches you add from Quick VS, in order. Add a
    round robin by selecting characters and using the right-click menu.
  - Choose whether to restart M.U.G.E.N after every match, and whether to shut
    down Windows when all matches are finished.
  - The character list can show all of chars, select.def, or your own choice.
  - In the character list, drag with the left button to reorder and with the right
    button to select several. Right-click to remove from the list (files are kept)
    or open the character data.

* New in beta 15
  - Moving a pinned window no longer combines it with other panels.
  - Drag in the lists of sprites, animations, frames and sounds to select rows.
  - The animation and sound lists have right-click menus with cut, copy, paste
    and more. Several animations can be selected and edited together.
  - A warning appears when inserting sprites may break colors (switch it under
    Sprites in Settings).
  - Add border is easier to find and shows the border with lines.
  - The light/dark mode switch is now a button at the top right.
  - "Text encoding" in Settings is now "Text", with font, weight and size.

* New in beta 14
  - Video can now start from the moment you press Record. It includes the title
    and character select, and keeps everything until you stop in one video.
    Outside matches, the values are blank.
  - Under Match recording in Settings, you can choose whether to compress video
    recordings (on at first), and whether to switch to the compressed data and
    delete the original while MMT is running (on at first). When off, MMT
    switches the next time it starts.
  - Every item under Accumulated data in Settings now has a limit.

* New in beta 13
  - Simplified Chinese has been added alongside Japanese and English. Change it
    under Language in Settings. The manual comes in all three languages.
  - Matches are recorded as Reconstruction unless you choose Video.
  - Video recordings are now converted as soon as you stop recording, even while
    M.U.G.E.N is still open. Until now they stayed very large until it closed.
    The video itself takes about 70% of the space of beta 12. Fast-moving frames
    are slightly softer.
  - Drag a zoomed playback bar with the right mouse button to move sideways.
  - Dragging a panel or window with the right button only pulls it loose. It
    never joins anything.

* New in beta 12
  - Replays now play sound effects and voices, for both Reconstruction and
    Video. A slider sets the volume. This works for recordings made with beta 12
    or later. Music is not included.
  - The playback bar can be zoomed with the mouse wheel or PageUp and PageDown.
    You can change the keys under Keyboard shortcuts in Settings.
  - The playback bar and buttons are now a panel of their own, Playback controls,
    which can be a separate window.
  - Videos made by the graphics card take about half the space of beta 11.

* New in beta 11
  - Dropping a panel in the middle of another one now stacks them as tabs. Hold
    Ctrl while releasing to keep it a window.
  - If recordings are about to exceed the limit, the match is paused and MMT asks
    whether to go on. You can turn this off under Match recording in Settings.
  - Replays can be saved as AVI. Drag the strip at the bottom of the timeline to
    select a range and save only that part as AVI or animated GIF. No sound.
  - Video recordings can be made by your graphics card. This is automatic when
    available. Conversion is much faster, but files are 2-3x as large.

* New in beta 10
  - Moving panels works differently. Dragging a heading pulls the panel out as a
    window at once, and the other panels move aside to show the result before
    you release. Release near an edge to place it beside, on a heading to stack
    as tabs, or in the middle to keep it a window. Esc cancels the drag.

* New in beta 9
  - Video recordings look much sharper. The screen is kept as it is during the
    match and converted to video in the background afterwards, at about the same
    size as before. Older recordings still open.
  - Fixed: characters were missing in reconstructions when M.U.G.E.N had many
    registered characters. Most recordings made with beta 8 or earlier now show
    them too.
  - The View menu can reset the layout of one screen or of everything.
  - In Settings, the Colors tab now comes first.

* New in beta 8
  - Sprites: rotate by 90 degrees, add borders, resize, export to CSV and build
    from it. Check SFF (was Check duplicates) also finds unneeded palettes and
    damaged sprites.
  - Animations: draw boxes with the mouse, and move, scale, rotate or copy the
    boxes of many frames at once.
  - Choose how pictures are shown (axis lines, background image, blending) and
    save the view as an image.
  - Sounds: cut, split, join and convert to a smaller format. Click the wave to
    place a mark; double-click to play.

* New in beta 7
  - Start and stop recording whenever you like. Press Record in Debug, and it
    turns into Recording. Press it again to stop.
  - M.U.G.E.N is paused and a window asks before starting and stopping. Choose
    reconstruction or video there. The window can be turned off in Settings.
  - The recording key is now F9 instead of F1. F1 (Player 2's life to zero)
    works as it normally does in M.U.G.E.N.
  - Keyboard shortcuts can be changed under Shortcuts in Settings.


[简体中文]
■ 使用方法
  1. 解压zip，放在桌面等可以写入的位置。
     (请不要直接在zip中运行，也不要放在 Program Files 中)
  2. 启动 MMT.exe，按 Chinese (简体中文)。
  3. 阅读使用条款，按“我已阅读”。
  4. 在接下来的窗口中，选择您自己的 Winmugen.exe。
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
  不包含 M.U.G.E.N 本体。支持 WinMUGEN 2002.04.14。

■ 数据的保存位置
  设置、录制和备份全部保存在 MMT.exe 旁边的 data 文件夹中。
  不使用 AppData 和注册表。要删除时，请删除整个文件夹。

■ 启动时 Windows 进行检查或发出警告
  由于没有发布者的签名，第一次运行新版本时，Windows 可能会检查其内容。
  请等待检查结束。

■ 更新到新版本
  关闭 MMT 后，把新zip的内容覆盖到同一文件夹。
  zip中没有 data 文件夹，因此设置会保留。

■ β19 的变化
  ・现在可以从零开始新建角色。在菜单“文件”→“新建角色…”中，会生成一个可以
    立即用于对战的临时人偶角色，之后再替换成您自己的图片和招式。

■ β18 的变化
  ・修正了部分角色的大头像 (9000,1) 因套用 pal1-12 而颜色错乱的问题。现在与
    M.U.G.E.N 的选人画面一样，使用图像自带的颜色。
  ・首次启动时和“帮助”菜单中可以查看使用条款与作者。

■ β17 的变化
  ・独立的窗口现在可以放在 MMT 的外面或其他显示器上。放在外面的窗口在移动 MMT 时
    会留在原处。
  ・快速对战和自动对战中，所有角色都是 AI 时，会以 M.U.G.E.N 的 WATCH 模式进行。
    只要有一个角色由人操作，就和以前一样是 VS MODE。
  ・快速对战的初始设置改为所有角色都是 AI，颜色为 1。更新后，上次的对战设置和
    自动对战列表会改为全部 AI (仅一次)。上次设置的 P1 和 P2 的颜色也会变为 1。

■ β16 的变化
  ・除非开启“自动开始录制”，否则在按“录制”或 F9 之前不会录制对战。
    以前使用“从头录制”的用户，请重新开启此项 (在调试画面，或设置的“对战录制”中)。
  ・录制方式改名为 重现式、录像式(仅对战)、录像式(含选人画面)。将鼠标移到名称上
    可查看说明。
  ・自动对战改为将快速对战中设定的对战逐场加入列表，并按顺序进行。循环赛可在角色
    列表中选择多个角色后，从右键菜单添加。
  ・可以选择自动对战时是否每场都重新启动 M.U.G.E.N，以及全部结束后是否关闭 Windows。
  ・角色列表可选择 chars 中的全部角色、select.def 或自行添加。
  ・在角色列表中，按住左键拖动可排序，按住右键拖动可选择多个。右键点击可从列表中
    删除 (不会删除文件) 或打开角色数据。

■ β15 的变化
  ・移动已固定在前面的窗口时，不再与其他面板结合。
  ・在图像、动画、帧和声音的列表中，按住左键拖动可选择多行。
  ・动画和声音的列表也有了剪切、复制、粘贴等右键菜单。
    可以同时选择并修改多个动画。
  ・插入图像可能导致颜色出错时会发出警告（可在设置的“精灵图”中切换）。
  ・添加边距更容易找到，并用线条显示现在的边距和要添加的边距。
  ・浅色/深色模式的切换移到了右上方的按钮。
  ・设置的“文字编码”改为“文字”，可以更改字体、粗细和大小。

■ β14 的变化
  ・录像式新增“从开始录制的那一刻起”。标题和选人画面也包括在内，
    到停止录制为止保存为一个录像。在对战之外，数值为空。
  ・可在设置的“对战录制”中选择是否压缩录像数据（最初为压缩）。
  ・可选择是否在 MMT 运行期间也切换为压缩后的数据并删除原始数据
    （最初为切换并删除）。关闭时，在下次启动 MMT 时切换。
  ・设置的“累积的数据”中的所有项目都可以设置上限。

■ β13 的变化
  ・新增简体中文。可在设置的“语言”中更改。
  ・对战录制最初为重现式。
  ・录像式在停止录制后立即转换为视频，M.U.G.E.N 仍然打开时也一样。
    视频的大小约为 β12 的七成，快速移动的画面会略微模糊。
  ・放大播放条后，可按住鼠标右键左右拖动。
  ・用右键拖动面板或窗口时，只会分离，不会与任何位置结合。
