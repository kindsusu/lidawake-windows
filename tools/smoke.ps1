# 만들어진 exe를 실제로 띄워 덮개 설정을 바꾸고, 강제 종료 뒤 되돌리는지 확인한다.
# 전원 설정을 바꾸므로 자동 시험 PC(CI)에서만 돌린다. 내 PC에서 돌리려면 -Force. 끝나면 처음 값으로 되돌린다.
param([string]$Exe = 'dist/app/LidAwake.exe', [string]$Screens = 'TestResults/screens', [switch]$Force)
$ErrorActionPreference = 'Stop'
if (-not $env:CI -and -not $Force) { throw '전원 설정을 바꾸는 시험입니다. 내 PC에서 돌리려면 -Force를 붙이세요.' }
$Exe = (Resolve-Path $Exe).Path
New-Item $Screens -ItemType Directory -Force | Out-Null
$Screens = (Resolve-Path $Screens).Path
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -Namespace Smoke -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string className, string title);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
delegate bool EachWindow(IntPtr window, IntPtr data);
[DllImport("user32.dll")] static extern bool EnumWindows(EachWindow each, IntPtr data);
[DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
[DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr w, IntPtr l, int flags, int timeout, out IntPtr result);
// 앱의 모든 창에 로그아웃해도 되는지 묻고(0x11), 다른 앱이 막아 취소됐다고 알린다(0x16, 0).
public static int CancelledSignOut(int process) {
    int asked = 0;
    EnumWindows((window, data) => {
        int owner; IntPtr result;
        GetWindowThreadProcessId(window, out owner);
        if (owner == process) {
            SendMessageTimeout(window, 0x11, IntPtr.Zero, IntPtr.Zero, 2, 5000, out result);
            SendMessageTimeout(window, 0x16, IntPtr.Zero, IntPtr.Zero, 2, 5000, out result);
            asked++;
        }
        return true;
    }, IntPtr.Zero);
    return asked;
}
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
public struct Area { public int Left, Top, Right, Bottom; }
[DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Area area);
[DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] static extern void mouse_event(int flags, int x, int y, int data, IntPtr extra);
// 작업 표시줄 안에 붙은 이 앱의 막대. 없으면 빈 배열
public static int[] Bar(int process) {
    IntPtr taskbar = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null), window = IntPtr.Zero;
    while (taskbar != IntPtr.Zero && (window = FindWindowEx(taskbar, window, null, null)) != IntPtr.Zero) {
        int owner; Area at;
        GetWindowThreadProcessId(window, out owner);
        if (owner == process && IsWindowVisible(window) && GetWindowRect(window, out at)) return new[] { at.Left, at.Top, at.Right, at.Bottom };
    }
    return new int[0];
}
[DllImport("user32.dll")] static extern IntPtr WindowFromPoint(long point);
// 그 자리를 누르면 받을 프로그램
public static int OwnerAt(int x, int y) { int owner; GetWindowThreadProcessId(WindowFromPoint(((long)y << 32) | (uint)x), out owner); return owner; }
// 진짜 마우스 입력. dx가 0이면 누르기, 아니면 그만큼 끌기. hold는 누르고 있는 시간(1000분의 1초)
public static void Mouse(int x, int y, int dx, int hold) {
    SetCursorPos(x, y); System.Threading.Thread.Sleep(200);
    mouse_event(2, 0, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(hold);
    for (int i = 1; dx != 0 && i <= 10; i++) { SetCursorPos(x + dx * i / 10, y); System.Threading.Thread.Sleep(40); }
    mouse_event(4, 0, 0, 0, IntPtr.Zero);
}
'@
# PowerShell은 화면 배율을 모른다. 앱처럼 실제 픽셀로 자리를 재고, 화면도 잘리지 않게 저장한다.
[Smoke.Native]::SetThreadDpiAwarenessContext([IntPtr](-4)) | Out-Null

$runOnce = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce'
$data = Join-Path ([IO.Path]::GetTempPath()) "LidAwake-smoke-$([guid]::NewGuid().ToString('N'))"
$env:LIDAWAKE_DATA = $data
New-Item $data -ItemType Directory | Out-Null

function Get-Lid {
    $values = @(& powercfg /qh SCHEME_CURRENT SUB_BUTTONS LIDACTION | Where-Object { $_ -match '0x' } | Select-Object -Last 2 | ForEach-Object { [Convert]::ToInt32(($_ -replace '.*0x', '').Trim(), 16) })
    if ($values.Count -ne 2) { throw '덮개 값을 읽지 못함' }
    "$($values[0]),$($values[1])"
}
function Set-Lid([int]$ac, [int]$dc) {
    & powercfg /setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION $ac
    & powercfg /setdcvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION $dc
    & powercfg /setactive SCHEME_CURRENT
}
function Wait-For([string]$what, [scriptblock]$test, [int]$seconds = 60) {
    $end = (Get-Date).AddSeconds($seconds)
    while (-not (& $test)) {
        if ((Get-Date) -gt $end) { Save-Screen 'failed'; throw "시간 초과: $what (덮개 값 $(Get-Lid))" }
        Start-Sleep -Milliseconds 300
    }
    Write-Host "  통과: $what"
}
function Assert-That([string]$what, [bool]$ok) { if (-not $ok) { throw "실패: $what (덮개 값 $(Get-Lid))" }; Write-Host "  통과: $what" }
function Save-Screen([string]$name) {
    try {
        $area = [Windows.Forms.SystemInformation]::VirtualScreen
        $image = New-Object Drawing.Bitmap $area.Width, $area.Height
        $canvas = [Drawing.Graphics]::FromImage($image)
        $canvas.CopyFromScreen($area.Location, [Drawing.Point]::Empty, $area.Size)
        $image.Save((Join-Path $Screens "$name.png"))
        $canvas.Dispose(); $image.Dispose()
    } catch { Write-Host "  화면 저장 못 함: $_" }
}
# 앱이 파일을 바꿔 쓰는 순간과 겹치면 다음 번에 다시 읽는다.
function Read-Data([string]$file) { try { [IO.File]::ReadAllText((Join-Path $data $file)) } catch { '' } }
function Get-Bar { ,@([Smoke.Native]::Bar($app.Id)) }
function Test-Panel { [Smoke.Native]::IsWindowVisible([Smoke.Native]::FindWindow([NullString]::Value, '깨어있기')) }
function Has-RestoreEntry { $null -ne (Get-ItemProperty $runOnce -Name LidAwakeRestore -ErrorAction SilentlyContinue) }

$first = Get-Lid
$app = $null
Write-Host "처음 덮개 값(충전기,배터리): $first"
try {
    Set-Lid 1 2
    Assert-That '시험용 값 준비' ((Get-Lid) -eq '1,2')

    Write-Host '1. 처음 실행: 물어보기 전에는 덮개 설정을 바꾸지 않는다'
    $app = Start-Process $Exe -PassThru
    Start-Sleep 12
    Assert-That '앱이 떠 있음' (-not $app.HasExited)
    Assert-That '덮개 값 그대로' ((Get-Lid) -eq '1,2')
    Save-Screen 'desktop-first-run'
    Stop-Process -Id $app.Id -Force; $app.WaitForExit()

    Write-Host '2. 대상 앱이 실행 중이면 자동으로 켜지고 덮개 설정을 바꾼다'
    $shell = (Get-Process -Id $PID).ProcessName
    @{ Introduced = $true; NtfyTopic = ''; SoundEnabled = $false
       Triggers = @(@{ Id = 'app:smoke'; Name = '시험 대상'; ProcessNames = @($shell); NameContains = @(); Enabled = $true; BuiltIn = $false }) } |
        ConvertTo-Json -Depth 5 | ForEach-Object { [IO.File]::WriteAllText((Join-Path $data 'settings.json'), $_) }
    $app = Start-Process $Exe -PassThru
    Wait-For '덮개 값이 0,0' { (Get-Lid) -eq '0,0' }
    Assert-That '원래 값을 파일에 남김' (Test-Path (Join-Path $data 'lid-lease.json'))
    Assert-That '다음 로그인 때 복구 예약' (Has-RestoreEntry)
    $requests = (& powercfg /requests) -join "`n"
    if ($LASTEXITCODE -eq 0) { Assert-That 'Windows가 잠자기 방지 요청을 인식' ($requests -match 'LidAwake\.exe') } else { Write-Host '  확인 못 함: powercfg /requests는 관리자 권한이 필요함' }

    Write-Host '3. 한 번 더 실행하면 새로 띄우지 않고 화면만 연다'
    $second = Start-Process $Exe -PassThru
    Assert-That '두 번째 실행은 바로 끝남' ($second.WaitForExit(15000) -and $second.ExitCode -eq 0)
    Start-Sleep 3
    Save-Screen 'desktop-panel'
    Remove-ItemProperty $runOnce -Name LidAwakeRestore
    $busy = Start-Process $Exe -ArgumentList '--restore' -PassThru -Wait
    Assert-That '유지 중의 로그인 복구는 값을 건드리지 않고 예약만 다시 검' ($busy.ExitCode -eq 0 -and (Get-Lid) -eq '0,0' -and (Has-RestoreEntry))

    Write-Host '   작업 표시줄 막대: 붙고, 눌리고, 끌리고, 탐색기가 다시 시작해도 돌아온다'
    Wait-For '막대가 작업 표시줄 안에 있음' { (Get-Bar).Count -eq 4 }
    $bar = Get-Bar
    $middle = [int](($bar[1] + $bar[3]) / 2)
    $center = [int](($bar[0] + $bar[2]) / 2)
    Assert-That '막대 자리의 마우스는 막대가 받음' ([Smoke.Native]::OwnerAt($center, $middle) -eq $app.Id)
    $open = Test-Panel
    [Smoke.Native]::Mouse($center, $middle, 0, 80)
    Wait-For '막대를 누르면 패널이 열리거나 닫힘' { (Test-Panel) -ne $open } 10
    Start-Sleep 1
    [Smoke.Native]::Mouse($center, $middle, 0, 80)
    Wait-For '한 번 더 누르면 반대로 됨' { (Test-Panel) -eq $open } 10
    if (-not (Test-Panel)) { Start-Sleep 1; [Smoke.Native]::Mouse($center, $middle, 0, 80); Wait-For '패널 열림' { Test-Panel } 10 }
    Start-Sleep 1
    Save-Screen 'desktop-bar'
    # 누르는 순간 패널이 초점을 잃고 닫힌다. 늦게 떼도 같은 클릭이 다시 열면 안 된다.
    [Smoke.Native]::Mouse($center, $middle, 0, 800)
    Start-Sleep 1
    Assert-That '길게 누르면 닫힌 채로 있음' (-not (Test-Panel))
    $step = if ($bar[0] -lt 200) { 60 } else { -60 }
    [Smoke.Native]::Mouse($center, $middle, $step, 80)
    Wait-For '끌면 자리가 바뀜' { $now = Get-Bar; $now.Count -eq 4 -and $now[0] -ne $bar[0] } 10
    $moved = Get-Bar
    Wait-For '옮긴 자리를 저장함' { (Read-Data 'settings.json') -match '"BarX":\d+' } 10
    Save-Screen 'desktop-bar-moved'
    # 탐색기를 끄면 열어 둔 폴더 창이 닫히므로 GitHub의 시험 PC에서만 한다.
    if ($env:RUNNER_ENVIRONMENT -eq 'github-hosted') {
        Get-Process explorer | Stop-Process -Force
        Start-Sleep 2
        if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
        Wait-For '탐색기가 다시 시작해도 막대가 돌아옴' { $now = Get-Bar; $now.Count -eq 4 -and [Math]::Abs($now[0] - $moved[0]) -le 2 }
        Assert-That '그동안 덮개 값 그대로' ((Get-Lid) -eq '0,0')
        Save-Screen 'desktop-bar-again'
    }

    Write-Host '4. 강제 종료하면 값이 남고, 복구 실행이 되돌린다'
    Stop-Process -Id $app.Id -Force; $app.WaitForExit()
    Assert-That '강제 종료 직후에는 값이 남아 있음' ((Get-Lid) -eq '0,0')
    $restore = Start-Process $Exe -ArgumentList '--restore' -PassThru -Wait
    Assert-That '복구 실행 성공' ($restore.ExitCode -eq 0)
    Assert-That '원래 값 1,2로 돌아옴' ((Get-Lid) -eq '1,2')
    Assert-That '기록과 예약을 지움' (-not (Test-Path (Join-Path $data 'lid-lease.json')) -and -not (Has-RestoreEntry))

    Write-Host '5. 강제 종료 뒤 앱을 다시 켜도 원래 값을 잃지 않고, 정상 종료하면 되돌린다'
    $app = Start-Process $Exe -PassThru
    Wait-For '다시 켜짐' { (Get-Lid) -eq '0,0' }
    Stop-Process -Id $app.Id -Force; $app.WaitForExit()
    $app = Start-Process $Exe -PassThru
    Wait-For '복구 후 다시 켜짐' { ((Get-Lid) -eq '0,0') -and ((Read-Data 'usage.json') -match '남은 덮개 설정 복구') }
    $asked = [Smoke.Native]::CancelledSignOut($app.Id)
    Assert-That "로그아웃이 취소되면 앱이 그대로 유지함(창 ${asked}개)" ($asked -gt 0 -and -not $app.WaitForExit(3000) -and (Get-Lid) -eq '0,0')
    $window = [Smoke.Native]::FindWindow([NullString]::Value, 'LidAwake')
    Assert-That '앱의 숨은 창을 찾음' ($window -ne [IntPtr]::Zero)
    [Smoke.Native]::PostMessage($window, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    Assert-That '정상 종료됨' ($app.WaitForExit(15000))
    Assert-That '원래 값 1,2로 돌아옴' ((Get-Lid) -eq '1,2')
    Assert-That '기록과 예약을 지움' (-not (Test-Path (Join-Path $data 'lid-lease.json')) -and -not (Has-RestoreEntry))
    Assert-That '오류 기록 없음' (-not (Test-Path (Join-Path $data 'error.log')))
    Write-Host '모두 통과'
}
finally {
    if ($app -and -not $app.HasExited) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
    $log = Join-Path $data 'error.log'
    if (Test-Path $log) { Write-Host '--- error.log'; Get-Content $log -Encoding UTF8 }
    $parts = $first.Split(',')
    Set-Lid ([int]$parts[0]) ([int]$parts[1])
    Remove-ItemProperty $runOnce -Name LidAwakeRestore -ErrorAction SilentlyContinue
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
