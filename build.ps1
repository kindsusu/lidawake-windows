# 시험하고 빌드해서 dist 폴더에 배포용 zip을 만든다. Windows와 .NET SDK 10이 필요하다.
#   .\build.ps1             시험 + 빌드 + 묶기
#   .\build.ps1 -SkipTests  시험 없이 빌드만
#   .\build.ps1 -SkipCore   판단 로직 시험만 빼고(CI는 그 시험을 다른 작업에서 동시에 돌린다)
param([switch]$SkipTests, [switch]$SkipCore)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) 실패 (코드 $LASTEXITCODE)" }
}

[xml]$props = Get-Content 'Directory.Build.props' -Encoding UTF8
$version = "$($props.Project.PropertyGroup.Version)".Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "버전을 읽을 수 없습니다: $version" }

if (-not $SkipTests) {
    if (-not $SkipCore) { Invoke-Dotnet test 'tests/Core/LidAwake.CoreTests.csproj' -c Release --logger 'trx' --results-directory TestResults }
    Invoke-Dotnet test 'tests/Windows/LidAwake.WindowsTests.csproj' -c Release --logger 'trx' --logger 'console;verbosity=detailed' --results-directory TestResults
}

$out = Join-Path $PSScriptRoot 'dist/app'
if (Test-Path 'dist') { Remove-Item 'dist' -Recurse -Force }
Invoke-Dotnet build 'src/App/LidAwake.csproj' -c Release -o $out
# 실행 파일 하나로 끝나야 한다. 다른 dll이 필요해졌다면 배포 방식부터 다시 정한다.
$extra = Get-ChildItem $out -File | Where-Object { $_.Name -ne 'LidAwake.exe' }
if ($extra) { throw "예상하지 못한 파일: $($extra.Name -join ', ')" }

$zip = "dist/LidAwake-$version-windows.zip"
Compress-Archive -Path "$out/LidAwake.exe", 'LICENSE', 'README.md' -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $PSScriptRoot "$zip.sha256"), "$hash  LidAwake-$version-windows.zip`n")
Write-Host "완료: $zip ($([math]::Round((Get-Item $zip).Length / 1KB)) KB)"
