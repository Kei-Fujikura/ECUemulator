# Windows PowerShell 5.1 or PowerShell 7. Only for the bundled Starter model.
$ErrorActionPreference = 'Stop'
$base = 'http://127.0.0.1:51000/api/v1'
function Send-UartLine([string]$Line, [string]$Expected) {
    $bytes = [Text.Encoding]::ASCII.GetBytes($Line + "`r`n")
    $hex = [BitConverter]::ToString($bytes).Replace('-','')
    $body = @{version=1; requestId=[guid]::NewGuid().ToString('N'); channel='UART1'; type='uart.tx'; data=$hex}
    $reply = Invoke-RestMethod -Method Post -Uri "$base/exchange" -ContentType 'application/json' -Body ($body | ConvertTo-Json -Compress) -TimeoutSec 5
    if ($reply.requestId -ne $body.requestId -or $reply.pending -or $reply.frames.Count -ne 1 -or !$reply.frames[0].data) {
        throw 'No complete UART response. Check StarterSeries.xlsx and CR LF.'
    }
    $rx = $reply.frames[0].data
    $expectedHex = [BitConverter]::ToString([Text.Encoding]::ASCII.GetBytes($Expected + "`r`n")).Replace('-','')
    Write-Output "TX $Line  $hex   RX $rx"
    if ($rx -ne $expectedHex) { throw "Expected $Expected" }
    Write-Output $Expected
}
$examples = Invoke-RestMethod "$base/uart/examples" -TimeoutSec 5
$vars = Invoke-RestMethod "$base/variables" -TimeoutSec 5
if ('Level' -notin $vars.name -or '4745543F0D0A' -notin $examples.data -or '5345543D310D0A' -notin $examples.data) {
    throw 'Open StarterSeries.xlsx CAM-01 in a dedicated instance.'
}
Send-UartLine 'SET=42' 'OK 42'
Send-UartLine 'GET?' 'LEVEL=42'
Invoke-RestMethod -Method Post -Uri "$base/ecu/reset" -TimeoutSec 5 | Out-Null
Send-UartLine 'GET?' 'LEVEL=10'
