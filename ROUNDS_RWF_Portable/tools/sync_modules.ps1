param([string]$Root = '')
# RWF Portable: profile.txt に従って modules/ の mod を BepInEx へ展開する（play のたびに実行）
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\sync_modules.ps1 [パックのフォルダ]
# 意味論は tools/sync_modules.sh と同じ。詳細は PLATFORM.md を参照。
$ErrorActionPreference = 'Stop'
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }

$Modules     = Join-Path $Root 'modules'
$ProfilePath = Join-Path $Root 'profile.txt'
$BepInExDir  = Join-Path $Root 'BepInEx'
$Plugins     = Join-Path $BepInExDir 'plugins'
$Patchers    = Join-Path $BepInExDir 'patchers'
$ConfigDir   = Join-Path $BepInExDir 'config'
$StatePath   = Join-Path $Plugins '.platform_state.txt'
$Marker      = '.deployed_by_platform'
$Utf8NoBom   = New-Object System.Text.UTF8Encoding $false

function Write-Warn([string]$msg) { Write-Host "注意: $msg" -ForegroundColor Yellow }

if (-not (Test-Path -LiteralPath $Plugins -PathType Container)) { throw "BepInEx/plugins が見つかりません: $Plugins" }
foreach ($d in $Patchers, $ConfigDir) {
    if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d | Out-Null }
}

function Test-ValidName([string]$n) {
    if (-not $n) { return $false }
    if ($n.StartsWith('.')) { return $false }
    return -not ($n.Contains('/') -or $n.Contains('\') -or $n.Contains(':'))
}

function Read-JsonText([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return '' }
    return ([System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) -replace "[`r`n]", '')
}

# module.json から文字列値を1つ取り出す（sh 版と同じく正規表現で読む）
function Get-JsonString([string]$path, [string]$key) {
    $m = [regex]::Match((Read-JsonText $path), '"' + $key + '"\s*:\s*"([^"]*)"')
    if ($m.Success) { return $m.Groups[1].Value } else { return '' }
}

function Get-JsonDeps([string]$path) {
    $m = [regex]::Match((Read-JsonText $path), '"dependencies"\s*:\s*\[([^\]]*)\]')
    if (-not $m.Success) { return @() }
    return @([regex]::Matches($m.Groups[1].Value, '"([^"]*)"') | ForEach-Object { $_.Groups[1].Value })
}

function Copy-Contents([string]$src, [string]$dst, [string[]]$exclude = @()) {
    Get-ChildItem -LiteralPath $src -Force | Where-Object { $exclude -notcontains $_.Name } | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $dst -Recurse -Force
    }
}

function Write-MarkerFile([string]$dir, [string]$name, [string]$version) {
    [System.IO.File]::WriteAllText((Join-Path $dir $Marker), "name=$name`nversion=$version`n", $Utf8NoBom)
}

# --- profile.txt を読む ---------------------------------------------------
$requested = New-Object System.Collections.Generic.List[string]
if (Test-Path -LiteralPath $ProfilePath -PathType Leaf) {
    foreach ($line in [System.IO.File]::ReadAllLines($ProfilePath, [System.Text.Encoding]::UTF8)) {
        $line = $line.TrimStart([char]0xFEFF)
        $i = $line.IndexOf('#')
        if ($i -ge 0) { $line = $line.Substring(0, $i) }
        $line = $line.Trim()
        if (-not $line) { continue }
        if ($requested.Contains($line)) { continue }
        $requested.Add($line)
    }
}

# --- 有効モジュールを展開 ------------------------------------------------
$deployed      = @{}
$deployedPatch = @{}
$keys  = New-Object System.Collections.Generic.List[string]
$names = New-Object System.Collections.Generic.List[string]
foreach ($name in $requested) {
    if (-not (Test-ValidName $name)) { Write-Warn "profile.txt の「$name」はモジュール名として使えないので無視しました"; continue }
    $src = Join-Path $Modules $name
    if (-not (Test-Path -LiteralPath $src -PathType Container)) { Write-Warn "「$name」は modules/ にないので無視しました"; continue }
    $dst = Join-Path $Plugins $name
    if ((Test-Path -LiteralPath $dst) -and -not (Test-Path -LiteralPath (Join-Path $dst $Marker))) {
        Write-Warn "BepInEx/plugins/$name は手動で置かれたもの（コア等）と名前が重なるので「$name」は展開しませんでした"; continue
    }
    $srcPatch = Join-Path $src 'patchers'
    $dstPatch = Join-Path $Patchers $name
    $hasPatch = Test-Path -LiteralPath $srcPatch -PathType Container
    if ($hasPatch -and (Test-Path -LiteralPath $dstPatch) -and -not (Test-Path -LiteralPath (Join-Path $dstPatch $Marker))) {
        Write-Warn "BepInEx/patchers/$name は手動で置かれたものと名前が重なるので「$name」は展開しませんでした"; continue
    }
    $version = Get-JsonString (Join-Path $src 'module.json') 'version'
    if (-not $version) { $version = 'unknown' }

    if (Test-Path -LiteralPath $dst) { Remove-Item -LiteralPath $dst -Recurse -Force }
    New-Item -ItemType Directory -Path $dst | Out-Null
    Copy-Contents $src $dst @('patchers', 'config', 'extra')
    Write-MarkerFile $dst $name $version
    $deployed[$name] = $true

    if ($hasPatch) {
        if (Test-Path -LiteralPath $dstPatch) { Remove-Item -LiteralPath $dstPatch -Recurse -Force }
        New-Item -ItemType Directory -Path $dstPatch | Out-Null
        Copy-Contents $srcPatch $dstPatch
        Write-MarkerFile $dstPatch $name $version
        $deployedPatch[$name] = $true
    }

    # config はまだ無いファイルだけ置く（ユーザーの設定を上書きしない・無効化しても消さない）
    $srcConf = Join-Path $src 'config'
    if (Test-Path -LiteralPath $srcConf -PathType Container) {
        $base = (Get-Item -LiteralPath $srcConf).FullName.TrimEnd('\', '/')
        Get-ChildItem -LiteralPath $srcConf -Recurse -Force -File | ForEach-Object {
            $rel = $_.FullName.Substring($base.Length + 1)
            $target = Join-Path $ConfigDir $rel
            if (-not (Test-Path -LiteralPath $target)) {
                $parent = Split-Path -Parent $target
                if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
                Copy-Item -LiteralPath $_.FullName -Destination $target
            }
        }
    }

    $keys.Add("$name@$version")
    $names.Add($name)
}

# --- 依存チェック（警告のみ） -------------------------------------------
# modules/ に無くても警告しない依存（土台が提供するもの、その別名、旧 UnboundLib）。
# tools/sync_modules.sh と tools/list_mods.py にも同じ一覧がある。変えるときは 3 つとも直すこと。
$NotInModulesOk = @(
    'BepInEx-BepInExPack_ROUNDS', 'BepInEx-BepInExPack', 'bbepis-BepInExPack',
    'olavim-RoundsWithFriends', 'willis81808-MMHook', 'Bknibb-UnboundLib_Bknibb',
    'willis81808-UnboundLib', 'olavim-UnboundLib'
)
foreach ($name in $names) {
    foreach ($dep in (Get-JsonDeps (Join-Path (Join-Path $Modules $name) 'module.json'))) {
        if (-not $dep) { continue }
        $i = $dep.LastIndexOf('-')
        $depmod = if ($i -ge 0) { $dep.Substring(0, $i) } else { $dep }
        if (Test-Path -LiteralPath (Join-Path $Modules $depmod) -PathType Container) {
            if (-not $deployed.ContainsKey($depmod)) {
                Write-Warn "「$name」は「$depmod」を必要としますが、profile.txt で有効になっていません"
            }
        } elseif ($NotInModulesOk -notcontains $depmod) {
            Write-Warn "「$name」は「$dep」を必要としますが、modules/ にありません（パックを配った人に確認してください）"
        }
    }
}

# --- 今回有効でない展開済みフォルダ（目印付きのみ）を片付ける -------------
Get-ChildItem -LiteralPath $Plugins -Directory -Force | ForEach-Object {
    if ($_.Name.StartsWith('.')) { return }
    if (-not (Test-Path -LiteralPath (Join-Path $_.FullName $Marker))) { return }
    if (-not $deployed.ContainsKey($_.Name)) {
        Remove-Item -LiteralPath $_.FullName -Recurse -Force
        Write-Output "無効化: $($_.Name)"
    }
}
Get-ChildItem -LiteralPath $Patchers -Directory -Force | ForEach-Object {
    if ($_.Name.StartsWith('.')) { return }
    if (-not (Test-Path -LiteralPath (Join-Path $_.FullName $Marker))) { return }
    if (-not $deployedPatch.ContainsKey($_.Name)) { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
}

# --- プロファイルハッシュと状態ファイル ----------------------------------
# 「name@version」を序数順（sh 版の LC_ALL=C sort と同じ）に並べ、各行末に LF を付けて連結した UTF-8 の SHA-256
$sorted = [string[]]$keys.ToArray()
[Array]::Sort($sorted, [System.StringComparer]::Ordinal)
$text = ''
foreach ($k in $sorted) { $text += "$k`n" }
$sha = [System.Security.Cryptography.SHA256]::Create()
$hash = -join ($sha.ComputeHash($Utf8NoBom.GetBytes($text)) | ForEach-Object { $_.ToString('x2') })

$patchNames = [string[]]@($deployedPatch.Keys)
[Array]::Sort($patchNames, [System.StringComparer]::Ordinal)
$state = New-Object System.Text.StringBuilder
[void]$state.Append("# RWF Portable の展開状態（tools/sync_modules が自動生成。編集しないでください）`n")
[void]$state.Append("synced_at=$(Get-Date -Format 'yyyy-MM-ddTHH:mm:ss')`n")
[void]$state.Append("profile_hash=$hash`n")
[void]$state.Append("enabled_count=$($sorted.Count)`n")
foreach ($k in $sorted) { [void]$state.Append("module=$k`n") }
foreach ($k in $patchNames) { [void]$state.Append("patcher=$k`n") }
$tmp = "$StatePath.tmp"
[System.IO.File]::WriteAllText($tmp, $state.ToString(), $Utf8NoBom)
Move-Item -LiteralPath $tmp -Destination $StatePath -Force

Write-Output "Profile: $($hash.Substring(0, 12)) (有効 $($sorted.Count) 個)"
foreach ($k in $sorted) { Write-Output "  $k" }
