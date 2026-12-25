# 一键打包可双击运行的 RimLens Windows 单文件程序 (.exe)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\RimLens.App\RimLens.App.csproj"
$outDir = Join-Path $root "dist\win-x64"

Write-Host "正在打包 RimLens (win-x64 自包含单文件)..." -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $outDir

Write-Host "打包完成！双击运行: $outDir\RimLens.exe" -ForegroundColor Green
