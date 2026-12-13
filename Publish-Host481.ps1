# Windows, VS2022 MSBuild and .NET Framework 4.8.1 targeting pack
param([string]$SimulatorZip)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
    $msbuild=& $vswhere -products '*' -version '[17.0,18.0)' -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
    if (!$msbuild) {throw 'MSBuild 17 not found'}
    & $msbuild tests/UartHost481/UartHost481.sln /t:Rebuild /p:Configuration=Release /verbosity:minimal
    if ($LASTEXITCODE) {throw 'Build failed'}
    $dist='out/UartHost481-16'
    if ((Test-Path $dist) -or (Test-Path "$dist.zip")) { $dist+='-'+(Get-Date -Format 'yyyyMMdd-HHmmss') }
    $client="$dist/Host481"
    New-Item "$client/bin/Release" -ItemType Directory -Force | Out-Null
    Get-ChildItem tests/UartHost481 -File | Copy-Item -Destination $client
    Copy-Item tests/UartHost481/bin/Release/UartHost481.exe* -Destination "$client/bin/Release"
    foreach ($name in 'Uart','Timer','Stream','Packet') {
        $option=@{Uart='';Timer=' --timed';Stream=' --stream';Packet=' --packet'}[$name]
        '@echo off',('"%~dp0Host481\bin\Release\UartHost481.exe"'+$option),'set "rc=%errorlevel%"','pause','exit /b %rc%' |
            Set-Content "$dist/Run-$( $name )Host481.cmd" -Encoding ascii
    }
    Copy-Item src/Shared/ExcelRequest.cs -Destination $client
    New-Item "$dist/Products/Starter" -ItemType Directory -Force |Out-Null
    Copy-Item samples/Products/Starter/* -Destination "$dist/Products/Starter"
    '@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\Starter\Starter.xlsx"','if not "%~1"=="" set "book=%~f1"','"%~dp0Host481\bin\Release\UartHost481.exe" --excel "%book%"','if errorlevel 1 goto done','set "job="','set /p "job=Request name (Enter to exit): "','if not defined job goto done','setlocal EnableDelayedExpansion','"%~dp0Host481\bin\Release\UartHost481.exe" --excel "!book!" "!job!"',':done','pause' | Set-Content "$dist/Run-ExcelHost481.cmd" -Encoding ascii
    New-Item "$dist/Products/CanDemo" -ItemType Directory -Force | Out-Null
    Copy-Item samples/Products/CanDemo/* -Destination "$dist/Products/CanDemo"
    $steps=@('@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\CanDemo\Can.xlsx"','if not "%~1"=="" set "book=%~f1"')
    foreach($job in 'ReadLevel','SetLevel 42','Lock','SetLevel 50','ReadLevel','Lock','Unlock') {
        $steps+=('"%~dp0Host481\bin\Release\UartHost481.exe" --can-excel "%book%" '+$job),'if errorlevel 1 goto failed'
    }
    $steps+='pause','exit /b 0',':failed','pause','exit /b 1'
    $steps|Set-Content "$dist/Run-CanHost481.cmd" -Encoding ascii
    New-Item "$dist/Products/SharedDemo" -ItemType Directory -Force |Out-Null
    Copy-Item samples/Products/SharedDemo/* -Destination "$dist/Products/SharedDemo"
    $shared=@('@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\SharedDemo\Shared.xlsx"','if not "%~1"=="" set "book=%~f1"','set "client=%~dp0Host481\bin\Release\UartHost481.exe"')
    foreach($job in '--can-excel "%book%" Power 1','--can-excel "%book%" WriteDrive Speed=1234 Temp=-125 Enabled=1 Mode=5 Fault=1','--text STATUS?','--text MODE=2','--can-excel "%book%" ReadDrive','--can-watch CAN1 18') {
        $shared+=('"%client%" '+$job),'if errorlevel 1 goto failed'
    }
    $shared+='"%client%" --can-excel "%book%" Power 0','if errorlevel 1 goto failed','pause','exit /b 0',':failed','pause','exit /b 1'
    $shared|Set-Content "$dist/Run-SharedHost481.cmd" -Encoding ascii
    New-Item "$dist/Products/MultiDemo" -ItemType Directory -Force |Out-Null
    Copy-Item samples/Products/MultiDemo/* -Destination "$dist/Products/MultiDemo"
    $multi=@('@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\MultiDemo\Multi.xlsx"','if not "%~1"=="" set "book=%~f1"','set "client=%~dp0Host481\bin\Release\UartHost481.exe"')
    foreach($job in '--can-excel "%book%" Power 1','--text DRIVE?','--text LINK?','--text CHECK','--text START','--text MUTE','--text CHECK','--text DRIVE?','--text LINK?','--can-excel "%book%" Power 0','--text DRIVE?','--text LINK?') {
        $multi+=('"%client%" '+$job),'if errorlevel 1 goto failed'
    }
    $multi+='pause','exit /b 0',':failed','pause','exit /b 1'
    $multi|Set-Content "$dist/Run-MultiHost481.cmd" -Encoding ascii
    New-Item "$dist/Products/ChainDemo" -ItemType Directory -Force |Out-Null
    Copy-Item samples/Products/ChainDemo/* -Destination "$dist/Products/ChainDemo"
    $chain=@('@echo off','setlocal DisableDelayedExpansion','set "book=%~dp0Products\ChainDemo\Chain.xlsx"','if not "%~1"=="" set "book=%~f1"','set "client=%~dp0Host481\bin\Release\UartHost481.exe"')
    foreach($job in '--can-excel "%book%" Ignition 1','--text-after 1200 INFO?','--text TEST','--text MUTE','--text TEST','--text RESUME','--text TEST','--can-excel "%book%" Ignition 0','--text INFO?') {
        $chain+=('"%client%" '+$job),'if errorlevel 1 goto failed'
    }
    $chain+='pause','exit /b 0',':failed','pause','exit /b 1'
    $chain|Set-Content "$dist/Run-ChainHost481.cmd" -Encoding ascii
    Compress-Archive -LiteralPath $dist -DestinationPath "$dist.zip"
    Write-Output "$dist.zip"
    if ($SimulatorZip) {
        $bundle="$dist-Bundle"
        Expand-Archive -LiteralPath $SimulatorZip -DestinationPath $bundle
        $folder=Get-ChildItem $bundle -Directory | Select-Object -First 1
        if (!$folder -or !(Test-Path (Join-Path $folder.FullName 'Start-ChainDemo.cmd'))) {throw 'Simulator 16 required'}
        Get-ChildItem $dist | Where-Object Name -ne 'Products' | Copy-Item -Destination $folder.FullName -Recurse
        Compress-Archive -LiteralPath $folder.FullName -DestinationPath "$bundle.zip"
        Write-Output "$bundle.zip"
    }
} finally { Pop-Location }










