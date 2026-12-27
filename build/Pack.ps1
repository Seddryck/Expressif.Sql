#Requires -Version 7.3
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

Push-Location (Split-Path $PSScriptRoot)
try {
    $project = 'Expressif.Sql/Expressif.Sql.csproj'
    $properties = (dotnet msbuild $project -nologo -getProperty:Version,TargetFrameworks,ExpressifVersion | ConvertFrom-Json).Properties
    $version = $properties.Version
    $frameworks = $properties.TargetFrameworks.Split(';')
    dotnet restore $project --locked-mode
    dotnet pack $project -c Release --no-restore -p:ContinuousIntegrationBuild=true -o artifacts/feed

    $package = "artifacts/feed/Expressif.Sql.$version.nupkg"
    $symbols = "artifacts/feed/Expressif.Sql.$version.snupkg"
    foreach ($path in @($package, $symbols)) {
        $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $path).Path)
        try {
            $extension = if ($path -eq $package) { 'dll' } else { 'pdb' }
            $expected = $frameworks | ForEach-Object { "lib/$_/Expressif.Sql.$extension" }
            $actual = @($zip.Entries.FullName | Where-Object { $_ -like "*.$extension" })
            if (Compare-Object $expected $actual) { throw "Unexpected assemblies or symbols in $path" }
            if ($path -eq $symbols) { continue }

            $reader = [IO.StreamReader]::new($zip.GetEntry('Expressif.Sql.nuspec').Open())
            try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata } finally { $reader.Dispose() }
            if ($metadata.id -cne 'Expressif.Sql' -or $metadata.version -cne $version) { throw 'Incorrect package identity' }
            $groups = $metadata.dependencies.group
            if (Compare-Object $frameworks $groups.targetFramework) { throw 'Unexpected dependency groups' }
            foreach ($group in $groups) {
                if (Compare-Object @('DubUrl.QueryModel', 'Expressif.Core') $group.dependency.id) {
                    throw "Unexpected runtime dependencies for $($group.targetFramework)"
                }
            }
            $reader = [IO.StreamReader]::new($zip.GetEntry('README.md').Open())
            try { $readme = $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
        finally { $zip.Dispose() }
    }

    # Isolate the consumer from any other locally installed build of the same version.
    $consumer = 'artifacts/consumer'
    New-Item -ItemType Directory -Force -Path $consumer | Out-Null
    $sample = [regex]::Match($readme, '(?s)```csharp\s+(.+?)```')
    if (!$sample.Success) { throw 'Expected a C# example in the package README' }
    $sample.Groups[1].Value + @'
if (result.Predicate is not DubUrl.QueryModel.Not { Operand: DubUrl.QueryModel.IsTrue }
    || result.Bindings["threshold"] is not 100m)
    throw new Exception("Unexpected translation");
Console.WriteLine($"Verified installed package on .NET {Environment.Version}");
'@ | Set-Content "$consumer/Program.cs"
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <CopyDocumentationFilesFromPackages>true</CopyDocumentationFilesFromPackages>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Expressif.Sql" Version="[$version]" />
    <PackageReference Include="Expressif.Library" Version="[$($properties.ExpressifVersion)]" />
  </ItemGroup>
</Project>
"@ | Set-Content "$consumer/Consumer.csproj"
    $cache = Join-Path (Resolve-Path artifacts) "packages-$((Get-FileHash $package).Hash.Substring(0, 12))"
    dotnet restore "$consumer/Consumer.csproj" --configfile build/Consumer.NuGet.Config --packages $cache
    $installed = Join-Path $cache "expressif.sql/$version/expressif.sql.$version.nupkg"
    if ((Get-FileHash $package).Hash -ne (Get-FileHash $installed).Hash) { throw 'Consumer used a different package' }
    foreach ($framework in $frameworks) {
        dotnet run --project "$consumer/Consumer.csproj" -c Release -f $framework --no-restore
    }
}
finally {
    Pop-Location
}
