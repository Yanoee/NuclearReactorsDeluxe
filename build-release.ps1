# Release build of all six plugin DLLs (Windows/Linux/Mac x Client/Server), deployed to $(ModDeployDir)\$(ModName).
# Same commands as the template's PluginToolbox "build", but needs only the .NET SDK (no .NET 8 runtime).
# Run from VS Code (task "NuclearReactorsDeluxe: build release") or:
#   powershell -NoProfile -ExecutionPolicy Bypass -File build-release.ps1

$builds = @(
    @{ Project = 'ClientProject\WindowsClient.csproj'; Rid = 'win-x64' },
    @{ Project = 'ClientProject\LinuxClient.csproj';   Rid = 'linux-x64' },
    @{ Project = 'ClientProject\MacClient.csproj';     Rid = 'osx-x64' },
    @{ Project = 'ServerProject\WindowsServer.csproj'; Rid = 'win-x64' },
    @{ Project = 'ServerProject\LinuxServer.csproj';   Rid = 'linux-x64' },
    @{ Project = 'ServerProject\MacServer.csproj';     Rid = 'osx-x64' }
)

foreach ($b in $builds) {
    Write-Host "== $($b.Project) ($($b.Rid), Release)" -ForegroundColor Cyan
    dotnet build (Join-Path $PSScriptRoot $b.Project) -c Release -r $b.Rid -nologo /p:Platform=AnyCPU /p:RuntimeFrameworkVersion=8.0.0
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Build failed: $($b.Project)" -ForegroundColor Red
        exit $LASTEXITCODE
    }
}

Write-Host 'Finished: all six targets built.' -ForegroundColor Green
