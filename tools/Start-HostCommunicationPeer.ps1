param(
    [Parameter(Mandatory=$true)][string]$EvidenceRoot,
    [int]$Port = 19785
)

# 正式 Host 通讯页面的独立本地对端。只处理本工具明确定义的验收报文，不代替设备协议。
$ErrorActionPreference = 'Stop'
if (-not [IO.Path]::IsPathRooted($EvidenceRoot)) { throw 'EvidenceRoot 必须是绝对路径。' }
[IO.Directory]::CreateDirectory($EvidenceRoot) | Out-Null
$peerStopFile = Join-Path $EvidenceRoot 'EndCommunicationPeer.flag'
if (Test-Path -LiteralPath $peerStopFile) { throw '本轮结束标记已存在，请使用新的证据目录。' }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
$activePeer = $null
try {
    $listener.Start()
    @{ processId=$PID; port=$Port; protocol='UTF8 CRLF'; startedUtc=[DateTime]::UtcNow.ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceRoot 'CommunicationPeerReady.json') -Encoding utf8
    while (-not (Test-Path -LiteralPath $peerStopFile)) {
        if (-not $listener.Pending()) { Start-Sleep -Milliseconds 50; continue }
        $activePeer = $listener.AcceptTcpClient()
        try {
            $peerStream = $activePeer.GetStream()
            $peerReader = [IO.StreamReader]::new($peerStream, [Text.UTF8Encoding]::new($false))
            $peerWriter = [IO.StreamWriter]::new($peerStream, [Text.UTF8Encoding]::new($false))
            $peerWriter.NewLine = "`r`n"
            $peerWriter.AutoFlush = $true
            while (-not (Test-Path -LiteralPath $peerStopFile)) {
                $pendingLine = $peerReader.ReadLineAsync()
                while (-not $pendingLine.IsCompleted -and -not (Test-Path -LiteralPath $peerStopFile)) { Start-Sleep -Milliseconds 50 }
                if (-not $pendingLine.IsCompleted) { break }
                $request = $pendingLine.GetAwaiter().GetResult()
                if ($null -eq $request) { break }
                $reply = if ($request -eq 'STATUS') { 'ACK:READY' } elseif ($request -eq 'SILENT') { $null } else { 'ERR:UNKNOWN_REQUEST' }
                @{ capturedUtc=[DateTime]::UtcNow.ToString('o'); request=$request; reply=$reply } |
                    ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path $EvidenceRoot 'CommunicationPeerFrames.jsonl') -Encoding utf8
                if ($null -ne $reply) { $peerWriter.WriteLine($reply) }
            }
        }
        catch [IO.IOException] {
            $_.Exception.ToString() | Add-Content -LiteralPath (Join-Path $EvidenceRoot 'CommunicationPeerDisconnects.log') -Encoding utf8
        }
        finally { $activePeer.Dispose(); $activePeer = $null }
    }
}
finally {
    if ($null -ne $activePeer) { $activePeer.Dispose() }
    $listener.Stop()
    @{ processId=$PID; stoppedUtc=[DateTime]::UtcNow.ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceRoot 'CommunicationPeerClosed.json') -Encoding utf8
}
