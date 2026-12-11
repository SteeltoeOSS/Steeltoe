#Requires -Version 7.4
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true

Write-Host "$(pwsh --version)"
Write-Host ".NET SDK $(dotnet --version)"

Remove-Item -Recurse -Force artifacts -ErrorAction SilentlyContinue

dotnet tool restore
dotnet build --configuration Release src
dotnet test src/Steeltoe.All.slnx --no-build --configuration Release -p:SkipGitPropertiesBuildTest=true --coverlet --results-directory artifacts/test-results --report-trx
dotnet dotnet-coverage collect -f cobertura -o artifacts/test-results/GitProperties.Build.Test.cobertura.xml -- dotnet test src/Management/test/GitProperties.Build.Test --no-build --configuration Release
dotnet reportgenerator "-reports:artifacts/test-results/*opencover*.xml;artifacts/test-results/*cobertura*.xml" "-targetdir:artifacts/coverage" -filefilters:-*.g.cs
