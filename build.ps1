#Requires -Version 7.4
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true

$artifactsDirectory = "artifacts"
$testResultsDirectory = "$artifactsDirectory/test-results"
$coverageReportDirectory = "$artifactsDirectory/coverage-report"
$packagesDirectory = "$artifactsDirectory/packages"

# Running as early as possible because docker-compose currently doesn't contain health checks.
# See https://github.com/SteeltoeOSS/Dockerfiles/issues/66.
docker-compose up --pull always --detach --wait

Write-Host "$(pwsh --version)"
Write-Host ".NET SDK $(dotnet --version)"

Remove-Item -Recurse -Force $artifactsDirectory -ErrorAction SilentlyContinue

dotnet tool restore
dotnet build --configuration Release src
dotnet test src/Steeltoe.All.slnx --no-build --configuration Release -p:SkipGitPropertiesBuildTest=true --filter-not-trait "Category=MemoryDumps" --coverlet --results-directory $testResultsDirectory --report-trx
dotnet test src/Management/test/Endpoint.Test --no-build --configuration Release --filter-trait "Category=MemoryDumps" --coverlet --results-directory $testResultsDirectory --report-trx --report-trx-filename "MemoryDumps_{asm}_{tfm}_{arch}.trx"
dotnet dotnet-coverage collect -f cobertura -o $testResultsDirectory/GitProperties.Build.Test.cobertura.xml -- dotnet test src/Management/test/GitProperties.Build.Test --no-build --configuration Release

# The -*.g.cs filter can be removed once coverlet applies exclude-by-file to constructors that span partial files.
# See https://github.com/coverlet-coverage/coverlet/issues/2124.
dotnet reportgenerator "-reports:$testResultsDirectory/*opencover*.xml;$testResultsDirectory/*cobertura*.xml" "-targetdir:$coverageReportDirectory" -filefilters:-*.g.cs

New-Item -ItemType Directory -Force $packagesDirectory | Out-Null
Get-ChildItem src -Recurse -Filter *.nupkg | Copy-Item -Destination $packagesDirectory
