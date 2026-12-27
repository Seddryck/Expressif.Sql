#Requires -Version 7.3
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

Push-Location (Split-Path $PSScriptRoot)
try {
    dotnet restore Expressif.Sql.slnx --locked-mode
    dotnet build Expressif.Sql.slnx -c Release --no-restore
    $frameworks = (dotnet msbuild Expressif.Sql/Expressif.Sql.csproj -nologo -getProperty:TargetFrameworks).Split(';')
    foreach ($framework in $frameworks) {
        $results = "artifacts/results/$framework"
        dotnet test Expressif.Sql.Testing -c Release -f $framework --no-build `
            --collect 'XPlat Code Coverage' --logger 'trx;LogFileName=tests.trx' --results-directory $results
        $counts = ([xml](Get-Content "$results/tests.trx" -Raw)).TestRun.ResultSummary.Counters
        if ([int]$counts.total -lt 1 -or $counts.passed -ne $counts.total) {
            throw "Expected a non-empty run with no failed or skipped tests for $framework."
        }
    }
}
finally {
    Pop-Location
}
