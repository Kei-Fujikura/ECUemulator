$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $dist = 'out/Ecu-Simulator-20'
    if (Test-Path -LiteralPath $dist) { $dist += '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') }
    dotnet publish src/Ecu.Simulator -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $dist
    if ($LASTEXITCODE) { throw 'Simulator publish failed' }
    Copy-Item -LiteralPath 'samples/StateMachine/Guide.html','samples/StateMachine/Voltage.png','README.md','design/ExcelMaintenance.md' -Destination $dist
    Copy-Item -LiteralPath 'samples/Uart/Guide.html','samples/Uart/Uart.png' -Destination "$dist/Uart"
    Copy-Item -LiteralPath 'samples/Virtual/Guide.html','samples/Virtual/ECU.postman_collection.json','tests/VirtualHost/Program.cs','tests/VirtualHost/VirtualHost.csproj' -Destination "$dist/Virtual"
    '@echo off','start "" "%~dp0Ecu.Simulator.exe" --virtual-only' | Set-Content "$dist/Start-Virtual.cmd" -Encoding ascii
    dotnet publish tests/UartHost -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:EnableCompressionInSingleFile=true -o "$dist/UartHost"
    if ($LASTEXITCODE) { throw 'UartHost publish failed' }
    Copy-Item -LiteralPath 'tests/UartHost/HostGuide.html','tests/UartHost/Program.cs','tests/UartHost/VirtualUartClient.cs','tests/UartHost/StreamingUartClient.cs','tests/UartHost/StreamDemo.cs','tests/UartHost/UartHost.csproj' -Destination "$dist/UartHost"
    Copy-Item -LiteralPath 'samples/Products/UartDemo/Guide.html','samples/Products/UartDemo/Product.png' -Destination "$dist/Products/UartDemo"
    '@echo off','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --table "%~dp0Products\UartDemo\EcuModel.xlsx"' | Set-Content "$dist/Start-UartDemo.cmd" -Encoding ascii
    '@echo off','"%~dp0UartHost\UartHost.exe" %*','pause' | Set-Content "$dist/Run-UartHost.cmd" -Encoding ascii
    Copy-Item -LiteralPath 'samples/Products/TimerDemo/Guide.html','samples/Products/TimerDemo/Timed.png' -Destination "$dist/Products/TimerDemo"
    '@echo off','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --table "%~dp0Products\TimerDemo\Timed.xlsx"' | Set-Content "$dist/Start-TimerDemo.cmd" -Encoding ascii
    '@echo off','"%~dp0UartHost\UartHost.exe" --timed','pause' | Set-Content "$dist/Run-TimerHost.cmd" -Encoding ascii
    Copy-Item -LiteralPath 'samples/Products/StreamDemo/Guide.html' -Destination "$dist/Products/StreamDemo"
    '@echo off','"%~dp0UartHost\UartHost.exe" --stream-variant','pause' | Set-Content "$dist/Run-VariantHost.cmd" -Encoding ascii
    '@echo off','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --table "%~dp0Products\StreamDemo\Stream.xlsx"' | Set-Content "$dist/Start-StreamDemo.cmd" -Encoding ascii
    '@echo off','"%~dp0UartHost\UartHost.exe" --stream','pause' | Set-Content "$dist/Run-StreamHost.cmd" -Encoding ascii
    Copy-Item -LiteralPath 'samples/Products/PacketDemo/Guide.html','samples/Products/PacketDemo/Packet.png' -Destination "$dist/Products/PacketDemo"
    '@echo off','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --table "%~dp0Products\PacketDemo\Packet.xlsx"' | Set-Content "$dist/Start-PacketDemo.cmd" -Encoding ascii
    Copy-Item 'samples/Virtual/QuickStart.html','samples/Virtual/Monitor.png' -Destination $dist
    '@echo off','setlocal DisableDelayedExpansion','if "%~1"=="" goto demo','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --monitor --table "%~f1"','exit /b',':demo','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --monitor --table "%~dp0Products\PacketDemo\Packet.xlsx"' | Set-Content "$dist/Start-Monitor.cmd" -Encoding ascii
    Copy-Item 'samples/Products/Starter/Guide.html','samples/Products/Starter/Assist.png','samples/Products/Starter/Add.png' -Destination "$dist/Products/Starter"
    '@echo off','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --monitor --table "%~dp0Products\Starter\Starter.xlsx"' | Set-Content "$dist/Start-Starter.cmd" -Encoding ascii
    Copy-Item 'samples/Products/CanDemo/Guide.html','samples/Products/CanDemo/Rules.png','samples/Products/CanDemo/Can.postman_collection.json' -Destination "$dist/Products/CanDemo"
    '@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\CanDemo\Can.xlsx"','if not "%~1"=="" set "book=%~f1"','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --table "%book%"' | Set-Content "$dist/Start-CanDemo.cmd" -Encoding ascii
    Copy-Item 'samples/Products/SharedDemo/Guide.html','samples/Products/SharedDemo/Shared.png' -Destination "$dist/Products/SharedDemo"
    '@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\SharedDemo\Shared.xlsx"','if not "%~1"=="" set "book=%~f1"','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --table "%book%"' | Set-Content "$dist/Start-SharedDemo.cmd" -Encoding ascii
    Copy-Item 'samples/StateMachine/Diagram.html','samples/StateMachine/Diagram.png' -Destination $dist
    '@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\TimerDemo\Timed.xlsx"','if not "%~1"=="" set "book=%~f1"','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --diagram --table "%book%"' | Set-Content "$dist/Start-Diagram.cmd" -Encoding ascii
    Copy-Item 'samples/Products/MultiDemo/Guide.html','samples/Products/MultiDemo/Multi.png','samples/Products/MultiDemo/Tree.png' -Destination "$dist/Products/MultiDemo"
    '@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\MultiDemo\Multi.xlsx"','if not "%~1"=="" set "book=%~f1"','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --diagram --table "%book%"' | Set-Content "$dist/Start-MultiDemo.cmd" -Encoding ascii
    Copy-Item 'samples/Products/ChainDemo/Guide.html','samples/Products/ChainDemo/Chain.png','samples/Products/ChainDemo/Actions.png' -Destination "$dist/Products/ChainDemo"
    '@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\ChainDemo\Chain.xlsx"','if not "%~1"=="" set "book=%~f1"','start "" "%~dp0Ecu.Simulator.exe" --virtual-only --diagram --table "%book%"' | Set-Content "$dist/Start-ChainDemo.cmd" -Encoding ascii
    dotnet run --project tests/Ecu.UiSmoke -c Release -- --samples "$dist/Products/Series"
    if ($LASTEXITCODE) { throw 'Variant sample generation failed' }
    Compress-Archive -LiteralPath $dist -DestinationPath "$dist.zip"
    Write-Output $dist
}
finally { Pop-Location }
















