# 潮宠 TidePet · 打包脚本（Windows PowerShell）
#
# 产出（方案 §J 疑点 6）：
#   TidePet-<版本>-win-x64.zip            自包含单文件包（含运行时）
#   TidePet-<版本>-win-x64-framework.zip  依赖运行时单文件包
#   checksums.txt                         SHA-256 校验表（更新器据此校验，失败拒绝更新）
#
# 用法（仓库根目录）：
#   pwsh ./tools/pack.ps1 -Version 0.1.0 `
#       -SelfContainedDir dist/selfcontained -FrameworkDir dist/framework -OutputDir dist

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$SelfContainedDir = "dist/selfcontained",
    [string]$FrameworkDir = "dist/framework",
    [string]$OutputDir = "dist"
)

$ErrorActionPreference = "Stop"

function New-Package {
    param([string]$SourceDir, [string]$ArchiveName, [string]$OutputDir)

    if (-not (Test-Path -LiteralPath $SourceDir)) {
        throw "找不到发布目录：$SourceDir（请先执行 dotnet publish）"
    }

    $destination = Join-Path $OutputDir $ArchiveName
    if (Test-Path -LiteralPath $destination) {
        Remove-Item -LiteralPath $destination -Force
    }

    # 角色包目录（若存在）一并打入，保证解压即用。
    Compress-Archive -Path (Join-Path $SourceDir "*") -DestinationPath $destination -CompressionLevel Optimal -Force

    $size = [math]::Round((Get-Item -LiteralPath $destination).Length / 1MB, 1)
    Write-Host ("已生成 {0}（{1} MB）" -f $ArchiveName, $size)
    return $destination
}

if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir | Out-Null
}

$selfContained = New-Package -SourceDir $SelfContainedDir -ArchiveName "TidePet-$Version-win-x64.zip" -OutputDir $OutputDir
$framework = New-Package -SourceDir $FrameworkDir -ArchiveName "TidePet-$Version-win-x64-framework.zip" -OutputDir $OutputDir

$checksumPath = Join-Path $OutputDir "checksums.txt"
$lines = foreach ($archive in @($selfContained, $framework)) {
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    "{0}  {1}" -f $hash, (Split-Path -Leaf $archive)
}

Set-Content -LiteralPath $checksumPath -Value $lines -Encoding utf8
Write-Host "已生成 checksums.txt（SHA-256 校验表）"
