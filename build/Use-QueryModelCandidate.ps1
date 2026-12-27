#Requires -Version 7.3
# Only a coordinated PR builds an unsigned candidate. Its content hash differs
# from the eventual NuGet release. Keep all other lock entries unchanged.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_EVENT_NAME -ne 'pull_request' -or $env:GITHUB_HEAD_REF -ne 'feat/portable-expressions') {
    throw 'Only use the pinned QueryModel candidate in the coordinated pull request.'
}
$package = Join-Path $env:QUERY_MODEL_FEED 'DubUrl.QueryModel.0.2.0.nupkg'
$hash = [Convert]::ToBase64String([Convert]::FromHexString((Get-FileHash $package -Algorithm SHA512).Hash))
foreach ($project in 'Expressif.Sql', 'Expressif.Sql.Testing') {
    $file = Join-Path $project 'packages.lock.json'
    $lock = Get-Content $file -Raw | ConvertFrom-Json -AsHashtable
    foreach ($framework in $lock.dependencies.Values) {
        $dependency = $framework['DubUrl.QueryModel']
        if ($dependency.resolved -ne '0.2.0') { throw 'Unexpected QueryModel version.' }
        $dependency.contentHash = $hash
    }
    $lock | ConvertTo-Json -Depth 32 | Set-Content $file
}
