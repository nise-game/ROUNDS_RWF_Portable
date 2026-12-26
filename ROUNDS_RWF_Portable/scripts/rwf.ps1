param([Parameter(Mandatory)][ValidateSet('install','play','uninstall')][string]$Action)
$ErrorActionPreference = 'Stop'
trap { Write-Host "エラー: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
$AppId = '1557740'
$Root = Split-Path -Parent $PSScriptRoot
$GameFiles = Join-Path $Root 'game_files'
$Preloader = Join-Path $Root 'BepInEx\core\BepInEx.Preloader.dll'

function Get-SteamPath {
    $p = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if (-not $p) { throw 'Steam が見つかりません。Steam をインストールしてください。' }
    return ($p -replace '/', '\')
}

function Get-GameDir {
    $steam = Get-SteamPath
    $libs = @($steam)
    $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
    if (Test-Path $vdf) {
        $libs += Select-String -Path $vdf -Pattern '"path"\s+"(.+)"' |
            ForEach-Object { $_.Matches[0].Groups[1].Value -replace '\\\\', '\' }
    }
    foreach ($l in ($libs | Select-Object -Unique)) {
        $exe = Join-Path $l 'steamapps\common\ROUNDS\ROUNDS.exe'
        if (Test-Path $exe) { return (Split-Path -Parent $exe) }
    }
    throw 'ROUNDS のインストール先が見つかりません。Steam で ROUNDS をインストールしてください。'
}

function Test-SameFile($a, $b) {
    (Test-Path $a) -and (Test-Path $b) -and ((Get-FileHash $a).Hash -eq (Get-FileHash $b).Hash)
}

# ゲームフォルダに 2 ファイルを置く。途中で失敗しても導入済みと誤認しないよう、winhttp.dll は最後に置く
function Install-GameFiles($game) {
    foreach ($f in 'doorstop_config.ini', 'winhttp.dll') {
        $dst = Join-Path $game $f
        $src = Join-Path $GameFiles $f
        if ((Test-Path $dst) -and -not (Test-SameFile $src $dst)) {
            $bak = "$dst.bak_" + (Get-Date -Format 'yyyyMMddHHmmss')
            Move-Item $dst $bak
            Write-Host "既存の $f を $bak に退避しました"
        }
        Copy-Item $src $dst -Force
    }
}

# 導入済みなら $true、未導入なら $false。このパック以外のファイルがあるときは、勝手に置き換えずに止まる
function Test-Installed($game) {
    # 2 ファイルとも一致したときだけ導入済み。片方だけ欠けていれば未導入として不足分を配置する
    $all = $true
    foreach ($f in 'winhttp.dll', 'doorstop_config.ini') {
        $dst = Join-Path $game $f
        if (Test-SameFile (Join-Path $GameFiles $f) $dst) { continue }
        if (Test-Path $dst) {
            throw "ゲームフォルダに、このパックのものと違う $f があります（ほかの mod ローダーや別の版のパックなど）。置き換えてよければ install.bat を実行してください（元のファイルは退避されます）: $dst"
        }
        $all = $false
    }
    return $all
}

# このパックの 2 ファイルを消し、install が退避した元のファイルがあれば一番新しいものを戻す
function Remove-GameFiles($game) {
    foreach ($f in 'winhttp.dll', 'doorstop_config.ini') {
        $dst = Join-Path $game $f
        if (Test-SameFile (Join-Path $GameFiles $f) $dst) {
            Remove-Item -LiteralPath $dst
            Write-Host "$f を削除しました"
            $bak = Get-ChildItem -LiteralPath $game -Filter "$f.bak_*" -File | Sort-Object Name | Select-Object -Last 1
            if ($bak) {
                Move-Item -LiteralPath $bak.FullName -Destination $dst
                Write-Host "退避していた元の $f を戻しました（$($bak.Name)）"
            }
        } elseif (Test-Path -LiteralPath $dst) {
            Write-Host "$f はこのパッケージ以外のもの (r2modman など) なので残しました"
        }
        Get-ChildItem -LiteralPath $game -Filter "$f.bak_*" -File | ForEach-Object {
            Write-Host "注意: 退避ファイルが残っています。不要なら手で削除してください: $($_.FullName)" -ForegroundColor Yellow
        }
    }
}

# 確認してから、このパックのフォルダごとゴミ箱へ移す
function Invoke-TrashOffer {
    Write-Host ''
    Write-Host 'このパックのフォルダもゴミ箱に入れますか？ 追加した mod と設定も一緒に入ります。'
    Write-Host "  $Root"
    $answer = Read-Host '入れる場合は y を入力してください [y/N]'
    if ($answer -notin 'y', 'yes') {
        Write-Host 'フォルダは残しました。不要になったら、フォルダごとゴミ箱に入れてください。'
        return
    }
    try {
        # 自分がフォルダを使用中にしないよう、作業フォルダを外へ移す
        Set-Location $env:TEMP
        [Environment]::CurrentDirectory = $env:TEMP
        Add-Type -AssemblyName Microsoft.VisualBasic
        # AllDialogs: ゴミ箱が使えず完全削除になる場合は、Windows が確認を出す
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($Root, 'AllDialogs', 'SendToRecycleBin', 'ThrowException')
        if (Test-Path -LiteralPath $Root) { throw 'フォルダが残っています' }
        Write-Host 'フォルダをゴミ箱に入れました。'
    } catch {
        Write-Host "注意: ゴミ箱に移せませんでした（$($_.Exception.Message)）。フォルダを開いている画面を閉じて、手でゴミ箱に入れてください: $Root" -ForegroundColor Yellow
    }
}

switch ($Action) {
    'install' {
        $game = Get-GameDir
        Write-Host "ROUNDS のフォルダ: $game"
        Install-GameFiles $game
        Write-Host ''
        Write-Host '導入しました。play.bat で mod 入り ROUNDS が起動します。'
        Write-Host '(Steam から普通に起動した場合は今まで通り mod なしです)'
    }
    'play' {
        if (Get-Process -Name ROUNDS -ErrorAction SilentlyContinue) { throw 'ROUNDS がすでに起動しています。終了してからもう一度実行してください。' }
        if (-not (Test-Path $Preloader)) { throw "BepInEx が見つかりません: $Preloader" }
        $game = Get-GameDir
        if (-not (Test-Installed $game)) {
            Write-Host "初回の導入をします。ROUNDS のフォルダ: $game"
            Install-GameFiles $game
        }
        if ($Preloader -match '[^\x20-\x7e]') {
            Write-Host '注意: このフォルダのパスに日本語などが含まれています。mod が読み込まれない場合は、英数字だけのパス (例: C:\Games\ROUNDS_RWF_Portable) に移してください。' -ForegroundColor Yellow
        }
        $steamExe = Join-Path (Get-SteamPath) 'steam.exe'
        $syncScript = Join-Path $Root 'tools\sync_modules.ps1'
        if (Test-Path -LiteralPath $syncScript) { & $syncScript -Root $Root }
        $launchArgs = "-applaunch $AppId --doorstop-enable true --doorstop-target `"$Preloader`""
        Write-Host 'mod 入り ROUNDS を起動します...'
        Start-Process -FilePath $steamExe -ArgumentList $launchArgs
    }
    'uninstall' {
        $game = Get-GameDir
        if (Get-Process -Name ROUNDS -ErrorAction SilentlyContinue) { throw 'ROUNDS が起動しています。終了してからもう一度実行してください。' }
        Remove-GameFiles $game
        Write-Host 'ゲームフォルダの片付けが終わりました。'
        Invoke-TrashOffer
    }
}
