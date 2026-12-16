param([Parameter(Mandatory)][string] $Version, [Parameter(Mandatory)][string] $StagingDirectory)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src/BYSUN.Registry.Demo.csproj'
dotnet build $project -c Release "-p:Version=$Version"
if ($LASTEXITCODE) { throw 'Demo build failed.' }
$assembly = Join-Path $PSScriptRoot 'src/bin/Release/net10.0/BYSUN.Registry.Demo.dll'
dotnet $assembly --self-test
if ($LASTEXITCODE) { throw 'Demo tests failed.' }
dotnet publish $project -c Release -r win-x64 --self-contained false "-p:Version=$Version" -o $StagingDirectory
if ($LASTEXITCODE) { throw 'Demo publish failed.' }
$result = & (Join-Path $StagingDirectory 'BYSUN.Registry.Demo.exe') --version
if ($LASTEXITCODE -or $result -cne $Version) { throw 'Published demo reports an unexpected version.' }
