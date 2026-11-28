param([switch]$Open)

$results = Join-Path $PSScriptRoot 'Cordi.Tests\bin\TestResults'
Remove-Item $results -Recurse -Force -ErrorAction SilentlyContinue

dotnet test --project (Join-Path $PSScriptRoot 'Cordi.Tests\Cordi.Tests.csproj') -c Test `
    --output detailed `
    --results-directory $results `
    --report-xunit-html --report-xunit-html-filename report.html
$code = $LASTEXITCODE

$report = Join-Path $results 'report.html'
if (Test-Path $report) {
    Write-Host "Report: $report"
    if ($Open) { Invoke-Item $report }
}

exit $code
