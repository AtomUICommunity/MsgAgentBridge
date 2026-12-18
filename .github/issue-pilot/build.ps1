# Run in the isolated source checkout, with no write token or API key.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = (Get-Location).Path
$destination = Join-Path (Split-Path $root) 'package'
$project = $env:PILOT_PROJECT
if (!$project) {
    $apps = @(Get-ChildItem src -Recurse -Filter *.csproj | Where-Object {
        (Get-Content -Raw -LiteralPath $_.FullName) -match '<OutputType>(WinExe|Exe)</OutputType>'
    })
    if ($apps.Count -ne 1) {
        throw 'Set PILOT_PROJECT to the application .csproj relative to the repository root.'
    }
    $project = $apps[0].FullName
}
if (!(Test-Path -LiteralPath $project -PathType Leaf)) { throw 'Application project is missing.' }
$tests = @(Get-ChildItem -Path tests -Recurse -Filter *.csproj -ErrorAction SilentlyContinue | Where-Object {
    $_.Name -match 'Tests?\.csproj$' -or
        (Get-Content -Raw -LiteralPath $_.FullName) -match '<IsTestProject>true</IsTestProject>'
})
if ($env:PILOT_CHECK) {
    dotnet run --project $env:PILOT_CHECK -c Release
}
foreach ($test in $tests) {
    dotnet test $test.FullName -c Release --logger trx --results-directory "$root/../test-results"
}
if ($tests.Count) {
    $results = @(Get-ChildItem "$root/../test-results" -Filter *.trx)
    if (!$results.Count) { throw 'Missing test reports.' }
    foreach ($report in $results) {
        $counters = ([xml](Get-Content -Raw -LiteralPath $report.FullName)).TestRun.ResultSummary.Counters
        if ([int]$counters.executed -eq 0 -or [int]$counters.failed -gt 0) { throw 'No passing test run.' }
    }
}
dotnet publish $project -c Release -r win-x64 --self-contained true -p:UseAppHost=true -o $destination "-p:InformationalVersion=$env:VERSION_ID"
if (!(Get-ChildItem -LiteralPath $destination -Filter *.exe)) { throw 'No executable produced.' }
$status = if ($tests.Count -or $env:PILOT_CHECK) { '测试已通过' } else { '未发现测试项目，仅验证编译和打包' }
@(
    "版本 $env:VERSION_ID"
    "构建 $env:RUN_URL"
    $status
) | Set-Content -LiteralPath "$destination/BUILD.txt" -Encoding utf8
Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "tests=$status" -Encoding utf8
