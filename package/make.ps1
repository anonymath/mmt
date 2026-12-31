# ポータブル版のzipを dist に作る。.NETは、このPCに入っている 10.0 の一番新しいものを入れる。
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dotnet = Split-Path (Get-Command dotnet).Source
$version = ([xml](Get-Content "$root\src\Workbench.App\Workbench.App.csproj" -Encoding UTF8)).SelectSingleNode('//Version').InnerText
$name = "MMT-$($version -replace '^.*-beta\.', 'beta')-portable"
# 前の残りが混ざらないよう、毎回新しい場所で組み立てる。
$work = Join-Path $env:TEMP ('mmt-' + [guid]::NewGuid()); $out = "$work\MMT"
# 前に作った部品には、このPCのフォルダーのパスが残っている。
dotnet clean "$root\src\Workbench.App" -c Release -v q
dotnet publish "$root\src\Workbench.App" -c Release -v q -p:DebugType=none -o $out
if ($LASTEXITCODE) { throw 'publish failed' }
foreach ($file in Get-ChildItem $out -Recurse -File) {
    if ([Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($file.FullName)).IndexOf("\$env:USERNAME\", [StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "$($file.Name) contains the user name" }
}
foreach ($part in 'host\fxr', 'shared\Microsoft.NETCore.App', 'shared\Microsoft.WindowsDesktop.App') {
    $from = Get-ChildItem "$dotnet\$part" -Directory -Filter '10.0.*' | Where-Object Name -match '^[\d.]+$' | Sort-Object { [version]$_.Name } | Select-Object -Last 1
    if (-not $from) { throw "$part 10.0 not found" }
    "$part $($from.Name)"
    New-Item -ItemType Directory "$out\runtime\$part" -Force | Out-Null
    Copy-Item $from.FullName "$out\runtime\$part" -Recurse
}
# MMTがたどらない部品を外す: 開発とデバッグ用、Windows Formsの設計用、VB、通信、データベース、古いWindowsの見た目、日本語と簡体字以外の文。
# System.Windows.Forms は残す。AvalonEditが、補完の窓と、打つ間にカーソルを隠すのに使う。
# リボンと WindowsFormsIntegration も残す。画面 (XAML) を読む時に、WPFが必ず開く。外す物を変えたら、m0/uitest/slim.sh で試す。
$unused = '^(' + (@(
    'createdump', 'mscordaccore.*', 'mscordbi', 'clretwrc', 'clrgc(exp)?', 'Microsoft\.DiaSymReader.*', 'System\.Diagnostics\.(EventLog\.Messages|PerformanceCounter)',
    'System\.Windows\.Forms\.Design.*', 'System\.(Drawing\.)?Design', 'PresentationFramework\.(Luna|Royale|Fluent)',
    'Microsoft\.VisualBasic.*', 'Microsoft\.CSharp', 'System\.CodeDom', 'System\.Data.*', 'System\.Transactions.*', 'System\.DirectoryServices', 'System\.Private\.DataContractSerialization',
    'msquic', 'System\.Net\.(Quic|HttpListener|WebSockets.*|Mail|Ping|ServerSentEvents|Http\.Json|WebClient)', 'System\.Formats\.Tar', 'System\.Threading\.Tasks\.Dataflow', 'System\.Linq\.(AsyncEnumerable|Queryable)'
) -join '|') + ')(\.resources)?\.(dll|exe)$'
foreach ($folder in Get-ChildItem "$out\runtime\shared\*\*" -Directory) {
    Get-ChildItem $folder.FullName -Directory | Where-Object Name -notin 'ja', 'zh-Hans' | Remove-Item -Recurse -Force
    Get-ChildItem $folder.FullName -Recurse -File | Where-Object Name -match $unused | Remove-Item -Force
}
Copy-Item "$dotnet\LICENSE.txt", "$dotnet\ThirdPartyNotices.txt" "$out\runtime"
Copy-Item "$PSScriptRoot\README.txt", "$PSScriptRoot\THIRD-PARTY-NOTICES.txt" $out
New-Item -ItemType Directory "$root\dist" -Force | Out-Null
$zip = "$root\dist\$name.zip"
Compress-Archive $out $zip -CompressionLevel Optimal -Force
Remove-Item -LiteralPath $work -Recurse -Force
'{0}  {1:0} MB' -f $zip, ((Get-Item $zip).Length / 1MB)
