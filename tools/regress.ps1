# 翻译回归测试：跑 corpus/ 的全部固定语料，和 corpus/baseline.json 比较误译率和延迟。
#
#   .\tools\regress.ps1                  # 跑一次并比较；变差时返回非 0
#   .\tools\regress.ps1 -Pack cs2        # 只跑某个术语包的语料
#   .\tools\regress.ps1 -Model qwen-plus # 换模型试试
#   .\tools\regress.ps1 -UpdateBaseline  # 确认没问题后，把这次结果存为新基线（记得提交 corpus/baseline.json）
#
# API Key：用主程序里保存的那个，或者设置环境变量 DASHSCOPE_API_KEY。
param(
    [string]$Pack = "",
    [string]$Model = "",
    [int]$Runs = 2,
    [int]$Par = 4,
    [switch]$UpdateBaseline
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$cliArgs = @("regress", "--runs", $Runs, "--par", $Par)
if ($Pack) { $cliArgs += @("--pack", $Pack) }
if ($Model) { $cliArgs += @("--model", $Model) }
if ($UpdateBaseline) { $cliArgs += "--update-baseline" }

dotnet run --project (Join-Path $root "src/GVT.Replay") -c Release -- @args
$code = $LASTEXITCODE

# 打开这次的比较结果
$md = Get-ChildItem (Join-Path $root "corpus/results") -Filter *.md -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($md) { Write-Host "比较结果：$($md.FullName)" }
exit $code
