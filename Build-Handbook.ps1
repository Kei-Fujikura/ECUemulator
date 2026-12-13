#Requires -Version 7.0
param([switch]$DocsOnly)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $pages = @('Start','Product','Design','Specification')
    $content = foreach ($page in $pages) {
        $article = (ConvertFrom-Markdown -Path "docs/$page.md").Html
        foreach ($target in $pages) {
            $article = $article.Replace('href="'+$target+'.md"','href="#'+$target+'"')
        }
        "<article id='$page'>$article</article>"
    }
    $template = Get-Content docs/Layout.html.in -Raw -Encoding utf8
    $template.Replace('@@CONTENT@@',($content -join [Environment]::NewLine)) | Set-Content docs/Guide.html -Encoding utf8
    if ($DocsOnly) { return }
    $folder = 'out/EcuSimulator-Handbook-21'
    if ((Test-Path $folder) -or (Test-Path "$folder.zip")) { $folder += '-'+(Get-Date -Format 'yyyyMMdd-HHmmss') }
    New-Item -ItemType Directory -Path "$folder/Runtime","$folder/docs" | Out-Null
    Copy-Item LICENSE,docs/Guide.html,samples/FirstRun/* -Destination $folder
    Copy-Item docs/*.md -Destination "$folder/docs"
    dotnet publish src/Ecu.Simulator -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o "$folder/Runtime"
    if ($LASTEXITCODE) {throw 'Publish failed'}
    dotnet run --project tests/Ecu.UiSmoke -c Release -- --samples "$folder/Runtime/Products/Series"
    if ($LASTEXITCODE) { throw 'Series generation failed' }
    New-Item -ItemType Directory "$folder/Host481" | Out-Null
    Copy-Item tests/UartHost481/App.config,tests/UartHost481/Guide.html,tests/UartHost481/*.cs,tests/UartHost481/*.csproj,tests/UartHost481/*.sln,src/Shared/ExcelRequest.cs -Destination "$folder/Host481"
    Copy-Item tests/UartHost/*.cs,tests/UartHost/*.csproj -Destination (New-Item -ItemType Directory "$folder/UartHost").FullName
    Copy-Item design/ExcelMaintenance.md -Destination "$folder/docs"
    Copy-Item samples/Virtual/ECU.postman_collection.json -Destination $folder
    Compress-Archive -LiteralPath $folder -DestinationPath "$folder.zip"
    Write-Output "$folder.zip"
} finally {Pop-Location}
