$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet build src/Ecu.StateMachine -c Release
    if ($LASTEXITCODE) { throw 'Library build failed' }
    $dist = 'out/Ecu.StateMachine-16'
    if (Test-Path -LiteralPath $dist) { $dist += '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') }
    New-Item -ItemType Directory -Path "$dist/Source" -Force | Out-Null
    Copy-Item -LiteralPath 'src/Ecu.StateMachine/Formula.cs','src/Ecu.StateMachine/Configuration.cs','src/Ecu.StateMachine/Voltage.cs','src/Ecu.StateMachine/Machine.cs','src/Ecu.StateMachine/ExcelTable.cs','src/Ecu.StateMachine/Ecu.StateMachine.csproj' -Destination "$dist/Source"
    Copy-Item -LiteralPath 'src/Ecu.StateMachine/bin/Release/net8.0/Ecu.StateMachine.dll','samples/StateMachine/VirtualCan.cs','samples/StateMachine/Guide.html','samples/StateMachine/Level.xlsx','samples/StateMachine/Power.xlsx','samples/StateMachine/Voltage.png' -Destination $dist
    Copy-Item samples/Products/MultiDemo -Recurse -Destination "$dist/MultiDemo"
    Compress-Archive -LiteralPath $dist -DestinationPath "$dist.zip"
}
finally { Pop-Location }



