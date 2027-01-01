param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Find-Node {
    $cmd = Get-Command node -ErrorAction SilentlyContinue
    if ($cmd -and (Split-Path -Leaf $cmd.Source) -ieq 'node.exe') { return $cmd.Source }
    $runtimes = Join-Path $HOME '.dsh\dsh-runtimes'
    if (Test-Path -LiteralPath $runtimes) {
        $found = Get-ChildItem -LiteralPath $runtimes -Recurse -Filter node.exe -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    throw 'node.exe not found. Run this from a DSH runtime or install Node.js.'
}

$manifest = Get-Content -LiteralPath (Join-Path $here 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$exe = Join-Path $here 'bin\DshFloatWidget.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "missing $exe; run build.ps1 first" }

if (-not $SkipTests) {
    $node = Find-Node
    & $node --check (Join-Path $here 'index.js')
    if ($LASTEXITCODE -ne 0) { throw 'index.js syntax check failed' }
    & $node --check (Join-Path $here 'client.js')
    if ($LASTEXITCODE -ne 0) { throw 'client.js syntax check failed' }
    & $node (Join-Path $here 'test\host-mock-test.mjs')
    if ($LASTEXITCODE -ne 0) { throw 'host mock tests failed' }
}

$dist = Join-Path $here 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$name = $manifest.name
$version = $manifest.version
$zip = Join-Path $dist ("{0}-{1}.zip" -f $name, $version)
$stageRoot = Join-Path $dist ('.stage-' + [guid]::NewGuid().ToString('N'))
$pluginDir = Join-Path $stageRoot 'dsh-float-widget'
New-Item -ItemType Directory -Path $pluginDir -Force | Out-Null
try {
    foreach ($item in $manifest.files) {
        $src = Join-Path $here $item
        if (-not (Test-Path -LiteralPath $src)) { throw "missing file listed in package.json files: $item" }
        $dst = Join-Path $pluginDir $item
        $parent = Split-Path -Parent $dst
        if ($parent) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        Copy-Item -LiteralPath $src -Destination $dst -Recurse -Force
    }
    # DSH reads the plugin manifest; pnpm pack includes it implicitly, a hand-built zip must copy it explicitly.
    Copy-Item -LiteralPath (Join-Path $here 'package.json') -Destination (Join-Path $pluginDir 'package.json') -Force
    $installNote = @(
        "DSH 悬浮窗插件 $version"
        ''
        '1. 将整个压缩包解压到任意文件夹（不要直接在压缩包里运行）。'
        '2. 打开 DeepSeek Harness 的 Plugins（插件）页面，选择安装本地插件 / Add plugin。'
        '3. 填入解压后的 dsh-float-widget 文件夹的绝对路径（例如 D:\Plugins\dsh-float-widget）。'
        '4. 安装后在插件列表中启用「悬浮窗 / Float Widget」。'
        ''
        '说明：DSH 插件管理器安装本地插件时需要选择文件夹，不直接读取 .zip；请先解压。'
        '文件夹内已包含预编译的 bin\DshFloatWidget.exe（Windows x64），无需安装 .NET SDK，也无需重新编译。'
        '本插件声明兼容 DSH 0.4.0-rc.2 及后续 0.4.x 预发布版本（engines.dsh = >=0.4.0-rc.2 <0.5.0-0）。'
    )
    Set-Content -LiteralPath (Join-Path $stageRoot '安装说明.txt') -Value $installNote -Encoding UTF8
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageRoot, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
} finally {
    if (Test-Path -LiteralPath $stageRoot) { Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue }
}

$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Write-Output ("package: {0}" -f $zip)
Write-Output ("size: {0} bytes" -f (Get-Item -LiteralPath $zip).Length)
Write-Output ("sha256: {0}" -f $hash)
