# BveRefViewer の性能を測るためのデータを作る(実際の BVE データは使わない。何度でも同じものを作れる)。
#
#   .\MakeBenchData.ps1 -Out <出力フォルダ> [-MapMB 50] [-XCount 2000] [-BigXMB 60] [-ExtraFiles 0]
#
# 作るもの(<出力フォルダ>\Scenarios の下):
#   bench_scenario.txt           シナリオ(Route と Vehicle を読む)
#   Bench\map.txt                大きなマップ(MapMB。距離程と Structure.Put の文を並べ、最後の方で他列車を読む)
#   Bench\sub.txt                include されるマップ(複数行に分かれた文・式で決まるファイル名を含む)
#   Bench\structures.txt         ストラクチャーリスト(小さな .x を XCount 個 + 大きな .x を1つ)
#   Bench\x\s*.x, Bench\big.x    テキスト形式の .x(大きな .x は BigXMB。最後の方にもテクスチャがある)
#   Bench\train\t*.txt           他列車ファイル
#   Bench\veh\vehicle.txt ほか   車両(パネル・サウンド)
#   Bench\veh\unref\…\*.dat      車両フォルダの中の、どこからも読まれないファイル(ExtraFiles 個。未参照ファイルの探索・列挙を測る)
#                                -ExtraLayout flat なら1つのフォルダに全部、nested なら 100 個ずつのフォルダに分ける
param(
    [Parameter(Mandatory = $true)][string]$Out,
    [int]$MapMB = 50,
    [int]$XCount = 2000,
    [int]$BigXMB = 60,
    [int]$ExtraFiles = 0,
    [ValidateSet('flat', 'nested')][string]$ExtraLayout = 'nested'
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $Out 'Scenarios'
$b = Join-Path $root 'Bench'
foreach ($d in @($b, "$b\x", "$b\tex", "$b\train", "$b\veh", "$b\unref")) { New-Item -ItemType Directory $d -Force | Out-Null }
$enc = New-Object System.Text.UTF8Encoding($false)
function W([string]$path, [string]$text) { [IO.File]::WriteAllText($path, $text, $enc) }

W "$root\bench_scenario.txt" "BveTs Scenario 2.00:utf-8`r`nRoute = Bench\map.txt`r`nVehicle = Bench\veh\vehicle.txt`r`nTitle = bench`r`n"

# 車両
W "$b\veh\vehicle.txt" "BveTs Vehicle 2.00:utf-8`r`nPanel = panel.txt`r`nSound = sound.txt`r`n"
W "$b\veh\panel.txt" "BveTs Instrument Panel 2.00:utf-8`r`n[This]`r`nDaytimeImage = panel.png`r`n"
W "$b\veh\sound.txt" "BveTs Vehicle Sound 2.00:utf-8`r`n[Run]`r`n0 = run.wav`r`n"
foreach ($f in 'panel.png', 'run.wav') { [IO.File]::WriteAllBytes("$b\veh\$f", [byte[]](1, 2, 3)) }

# テクスチャ(小さなダミー)
foreach ($t in 'a', 'b', 'last') { [IO.File]::WriteAllBytes("$b\tex\$t.png", [byte[]](1, 2, 3)) }

# 小さな .x
$xs = New-Object System.Text.StringBuilder
for ($i = 0; $i -lt $XCount; $i++) {
    $tex = if ($i % 2 -eq 0) { 'a' } else { 'b' }
    W "$b\x\s$i.x" ("xof 0302txt 0032`r`nMaterial m { 1;1;1;1;; 0; 0;0;0;; 0;0;0;;`r`n TextureFilename {`r`n  ""..\\tex\\$tex.png"";`r`n }`r`n}`r`n")
    [void]$xs.Append("s$i, x\s$i.x`r`n")
}
[void]$xs.Append("big, big.x`r`n")
W "$b\structures.txt" ("BveTs Structure List 2.00:utf-8`r`n" + $xs.ToString())

# 大きな .x(行をたくさん並べ、最初と最後にテクスチャ)
$w = New-Object IO.StreamWriter("$b\big.x", $false, $enc)
$w.Write("xof 0302txt 0032`r`nMaterial a { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; TextureFilename { ""tex\\a.png""; } }`r`nMesh {`r`n")
$line = "  1.000000;2.000000;3.000000;,`r`n"
$target = [long]$BigXMB * 1024 * 1024
for ($n = 0L; $n -lt $target; $n += $line.Length) { $w.Write($line) }
$w.Write("}`r`nMaterial z { 1;1;1;1;; 0; 0;0;0;; 0;0;0;;`r`n TextureFilename {`r`n  ""tex\\last.png"";`r`n }`r`n}`r`n")
$w.Close()

# 他列車
for ($i = 1; $i -le 20; $i++) { W "$b\train\t$i.txt" "BveTs Train 1.00:utf-8`r`n" }

# include されるマップ(複数行の文・式)
W "$b\sub.txt" ("BveTs Map 2.02:utf-8`r`n`$dir = 'train\\';`r`nTrain.Add('t1', `$dir + 't1.txt', 'L', 1);`r`n" +
    "Train['t2'].Load(`r`n   'train\\t2.txt',`r`n   'L', 1);`r`n`$r = 'train\\t' + ceil(rand(20)) + '.txt';`r`nTrain.Add('r', `$r, 'L', 1);`r`n")

# 大きなマップ
$w = New-Object IO.StreamWriter("$b\map.txt", $false, $enc)
$w.Write("BveTs Map 2.02:utf-8`r`nStructure.Load('structures.txt');`r`ninclude 'sub.txt';`r`n")
$target = [long]$MapMB * 1024 * 1024
$d = 0; $n = 0L
while ($n -lt $target) {
    $s = "$d;`r`nStructure['s$($d % $XCount)'].Put('0', 0, 0, 0, 0, 0, 0, 1, 25); # コメント`r`n"
    $w.Write($s); $n += $s.Length; $d += 25
}
$w.Write("Train.Add('t20', 'train\\t20.txt', 'L', 1);`r`n")
$w.Close()

# 読まれないファイル(車両フォルダの中)
$bytes = [byte[]](1, 2, 3)
for ($i = 0; $i -lt $ExtraFiles; $i++) {
    $d = if ($ExtraLayout -eq 'flat') { "$b\veh\unref" } else { "$b\veh\unref\d{0}\e{1}" -f [int][math]::Floor($i / 1000), ([int][math]::Floor($i / 100) % 10) }
    if (($i % 100) -eq 0) { [void][IO.Directory]::CreateDirectory($d) } # 100 個ごとにフォルダが変わる(flat でも作り直すだけ)
    [IO.File]::WriteAllBytes("$d\u$i.dat", $bytes)
}

"made: $root"
"  map.txt {0:N1} MB, big.x {1:N1} MB, small .x {2}, unreferenced {3}" -f ((Get-Item "$b\map.txt").Length / 1MB), ((Get-Item "$b\big.x").Length / 1MB), $XCount, $ExtraFiles
