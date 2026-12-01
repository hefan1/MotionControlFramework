param(
    [Parameter(Mandatory)][int]$Port,
    [Parameter(Mandatory)][string]$OutputPath,
    [int]$Seconds = 45
)
$ErrorActionPreference = 'Stop'

# 只读 API 证据：不获取控制权，不改变轴、IO 或模型反馈。
function Read-Controller([hashtable]$Request) {
    $client = [Net.Sockets.TcpClient]::new()
    try {
        $client.ReceiveTimeout = 2000
        $client.SendTimeout = 2000
        $client.Connect('127.0.0.1', $Port)
        $stream = $client.GetStream()
        $writer = [IO.StreamWriter]::new($stream, [Text.UTF8Encoding]::new($false))
        $writer.AutoFlush = $true
        $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8)
        $writer.WriteLine(($Request | ConvertTo-Json -Compress))
        $response = $reader.ReadLine() | ConvertFrom-Json
        if ($response.ok -ne $true) { throw "只读采样失败：$($response.error)" }
        return $response
    } finally { $client.Dispose() }
}

$destination = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $destination) { throw '不能覆盖已有路径证据。' }
$writer = [IO.StreamWriter]::new([IO.File]::Open($destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read), [Text.UTF8Encoding]::new($false))
try {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
        $entry = [ordered]@{
            utc = [DateTime]::UtcNow.ToString('O')
            x = (Read-Controller @{ command = 'readAxis'; axis = 0 }).axisState
            y = (Read-Controller @{ command = 'readAxis'; axis = 1 }).axisState
            actualDo = (Read-Controller @{ command = 'readOutput'; channel = 0 }).value
        }
        $writer.WriteLine(($entry | ConvertTo-Json -Depth 8 -Compress))
        $writer.Flush()
        Start-Sleep -Milliseconds 100
    }
} finally { $writer.Dispose() }
