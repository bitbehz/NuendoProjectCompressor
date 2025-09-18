# build-release.ps1
param(
    [Parameter(Mandatory=$true)]
    [string]$Version,
    [string]$TargetFramework = "net8.0"  
)

Write-Host "Building NuendoProjectCompressor v$Version..."

# Clean previous builds
Remove-Item -Path "./bin" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -Path "./*.zip" -Force -ErrorAction SilentlyContinue

$platforms = @("win-x64", "win-x86")

foreach ($platform in $platforms) {
    Write-Host "Building for $platform..."
        
    dotnet publish -c Release --self-contained true -r $platform
        
    $publishPath = "./bin/Release/$TargetFramework/$platform/publish"
    
    if (Test-Path $publishPath) {
        Write-Host "Creating ZIP for $platform..."
        Compress-Archive -Path "$publishPath/*" -DestinationPath "./NuendoProjectCompressor-v$Version-$platform.zip" -Force
    } else {
        Write-Host "Warning: Publish directory not found at $publishPath" -ForegroundColor Yellow
    }
}

Write-Host "Build complete! ZIP files created:"
Get-ChildItem -Path "./*.zip" | ForEach-Object { Write-Host "  - $($_.Name)" }