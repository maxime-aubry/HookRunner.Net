# Build a real consumer from the packages produced by this checkout.
. "$PSScriptRoot/ci-common.ps1"
Push-Location $RepositoryRoot
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $smoke = Join-Path $RepositoryRoot 'artifacts/consumer'
    $feed = Join-Path $smoke 'feed'
    $consumer = Join-Path $smoke ('host-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $feed, $consumer | Out-Null
    foreach ($project in @('Domain', 'Application', 'Infrastructure', 'Cli')) {
        Invoke-Checked $dotnet @('pack', "src/HookRunner.$project/HookRunner.$project.csproj", '-c', 'Release', '--no-build', '-o', $feed)
    }
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><IsPackable>false</IsPackable><AllowUnsafeBlocks>true</AllowUnsafeBlocks></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="HookRunner.Cli" VersionOverride="1.0.0" />
    <PackageReference Include="Scrutor" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" />
    <None Include="appsettings.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
'@ | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $consumer 'Consumer.csproj')
    foreach ($entry in @('Hosting', 'Hooks', 'Commands', 'Services', 'Observations', 'appsettings.json')) {
        Copy-Item -LiteralPath "fixtures/HookRunner.TestHost/$entry" -Destination $consumer -Recurse -Force
    }
    $escapedFeed = [Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources><clear /><add key="checkout" value="$escapedFeed" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping>
    <packageSource key="checkout"><package pattern="HookRunner.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $consumer 'NuGet.Config')
    $packageCache = Join-Path $smoke ('cache-' + [Guid]::NewGuid().ToString('N'))
    Invoke-Checked $dotnet @('restore', "$consumer/Consumer.csproj", '--packages', $packageCache, '--force')
    Invoke-Checked $dotnet @('build', "$consumer/Consumer.csproj", '-c', 'Release', '--no-restore')
    '<Solution />' | Set-Content -Encoding UTF8 -LiteralPath "$smoke/Consumer.slnx"
    $observation = Join-Path $smoke 'observation.json'
    $inputJson = @{ session_id = 'package-session'; hook_event_name = 'Stop'; cwd = $smoke; observation_path = $observation } | ConvertTo-Json -Compress
    $consumerIsMacOS = $false
    if ($env:OS -ne 'Windows_NT') { $consumerIsMacOS = (& uname -s) -eq 'Darwin' }
    if ($consumerIsMacOS) {
        $diagnosticPath = Join-Path $smoke 'containment-refusal.txt'
        $inputJson | & $dotnet "$consumer/bin/Release/net11.0/Consumer.dll" execute INSPECT --agent codex 2> $diagnosticPath
        if ($LASTEXITCODE -ne 2 -or (Get-Content -Raw -LiteralPath $diagnosticPath) -notmatch 'Strict process-family containment is unavailable') {
            throw 'The NuGet consumer did not refuse unsupported strict macOS containment.'
        }
        'NuGet consumer correctly refused unsupported strict macOS containment; native hook execution was not tested.'
        return
    }
    foreach ($agent in @('codex', 'claude')) {
        if (Test-Path -LiteralPath $observation) { Remove-Item -LiteralPath $observation }
        $inputJson | & $dotnet "$consumer/bin/Release/net11.0/Consumer.dll" execute INSPECT --agent $agent
        if ($LASTEXITCODE -ne 0) { throw "The NuGet consumer failed for $agent." }
        $actual = Get-Content -Raw -LiteralPath $observation | ConvertFrom-Json
        if ($actual.Dependency -cne 'consumer-service' -or $actual.Options.TimeoutSeconds -ne 37 -or $actual.Options.Projects.Count -ne 0) {
            throw 'The NuGet consumer did not receive its dependency and prepared options.'
        }
        if ($actual.Invocation.Agent -cne $agent -or $actual.Invocation.EventName -cne 'Stop' -or $actual.Invocation.SessionId -cne 'package-session' -or $actual.Invocation.OriginalJson.TrimEnd() -cne $inputJson) {
            throw "The NuGet consumer did not receive the native $agent event."
        }
    }
    New-Item -ItemType Directory -Force -Path "$smoke/agent" | Out-Null
    $commandObservation = Join-Path $smoke 'commands.json'
    $commandInput = @{ session_id = 'package-command-session'; hook_event_name = 'Stop'; cwd = $smoke; observation_path = $commandObservation } | ConvertTo-Json -Compress
    $commandInput | & $dotnet "$consumer/bin/Release/net11.0/Consumer.dll" execute commands --agent codex
    if ($LASTEXITCODE -ne 0) { throw 'The NuGet consumer command composition failed.' }
    $commandResult = Get-Content -Raw -LiteralPath $commandObservation | ConvertFrom-Json
    if ($commandResult.ExitCode -ne 17 -or $commandResult.StandardOutput -cne ('x' * 9001 + ' stdout-tail') -or $commandResult.StandardError -cne ('y' * 9001 + ' stderr-tail')) {
        throw 'The NuGet consumer did not receive complete native command results.'
    }
    'NuGet consumer, child execution and command composition passed.'
} finally { Pop-Location }
