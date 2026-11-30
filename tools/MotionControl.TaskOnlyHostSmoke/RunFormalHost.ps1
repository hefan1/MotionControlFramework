param(
    [Parameter(Mandatory = $true)][string]$ProjectRoot,
    [Parameter(Mandatory = $true)][string]$HostExe
)

$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath($ProjectRoot)
$exe = [System.IO.Path]::GetFullPath($HostExe)
$marker = Join-Path $root 'EquipmentProject.json'
$backendPath = Join-Path $root 'Machine01\Parameters\ControllerBackend.json'
if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) { throw "v2 工程入口不存在：$marker" }
if (-not (Test-Path -LiteralPath $backendPath -PathType Leaf)) { throw "控制器选择文件不存在：$backendPath" }
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "正式 Host exe 不存在：$exe" }
$project = Get-Content -LiteralPath $marker -Raw -Encoding UTF8 | ConvertFrom-Json
$backend = Get-Content -LiteralPath $backendPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($project.schemaVersion -ne 2 -or $project.machineId -ne 'Machine01' -or $backend.backend -ne 'Virtual') {
    throw '仅允许启动 Machine01 的 v2 Virtual 测试工程。'
}
if ([System.IO.Path]::GetFileName($exe) -ne 'MotionControl.Host.Wpf.exe' -or $exe -notmatch '\\bin\\Release\\net48\\') {
    throw '请指定 Release 正式 Host exe。'
}
$existing = Get-Process -Name 'MotionControl.Host.Wpf' -ErrorAction SilentlyContinue
if ($existing) {
    $details = $existing | ForEach-Object { "PID=$($_.Id) $($_.Path)" }
    throw ("已有正式 Host 运行，请先完成其收尾：" + ($details -join '; '))
}
$process = Start-Process -FilePath $exe -ArgumentList @('--simulation-config-root', ('"' + $root + '"')) -PassThru
Write-Output "正式 Host 已启动：PID=$($process.Id)"
Write-Output "exe=$exe"
Write-Output "工程=$root"
Write-Output '在设备工程页连接本机软件控制器，再按设备准备、复位、启动等入口操作。'
