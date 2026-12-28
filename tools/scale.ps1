# 시험 PC의 화면 해상도와 배율을 바꾼다. 노트북에서 흔한 125~200% 배율을 GitHub의 시험 PC에서 재현할 때 쓴다.
# 배율을 바꾸는 공식 명령이 없어 설정 앱이 쓰는 호출(문서에 없는 -3, -4번)을 쓴다. 내 PC에서는 돌리지 않는다.
param([int]$Percent = 150, [int]$Width = 1920, [int]$Height = 1080)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'GitHub의 시험 PC에서만 돌립니다.' }
Add-Type -Namespace Smoke -Name Display -MemberDefinition @'
[DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out int paths, out int modes);
[DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref int paths, byte[] path, ref int modes, byte[] mode, IntPtr topology);
[DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
[DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(byte[] packet);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int mode, byte[] settings);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(byte[] settings, int flags);
[DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
[DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string name, string title);
static readonly int[] Steps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
static byte[] Packet(int type, int size, byte[] path) {
    byte[] packet = new byte[size];
    BitConverter.GetBytes(type).CopyTo(packet, 0); BitConverter.GetBytes(size).CopyTo(packet, 4);
    Array.Copy(path, 0, packet, 8, 12);
    return packet;
}
public static string Resolution(int width, int height) {
    byte[] settings = new byte[220];                       // DEVMODEW
    BitConverter.GetBytes((short)220).CopyTo(settings, 68);
    if (!EnumDisplaySettings(null, -1, settings)) return "읽지 못함";
    string before = BitConverter.ToInt32(settings, 172) + "x" + BitConverter.ToInt32(settings, 176);
    BitConverter.GetBytes(0x180000).CopyTo(settings, 72);  // DM_PELSWIDTH | DM_PELSHEIGHT
    BitConverter.GetBytes(width).CopyTo(settings, 172); BitConverter.GetBytes(height).CopyTo(settings, 176);
    return before + " -> " + width + "x" + height + " 결과 " + ChangeDisplaySettings(settings, 1);
}
public static string Scale(int percent) {
    int paths, modes;
    int error = GetDisplayConfigBufferSizes(2, out paths, out modes);
    if (error != 0) return "화면 목록 오류 " + error;
    byte[] path = new byte[72 * paths], mode = new byte[64 * modes];
    error = QueryDisplayConfig(2, ref paths, path, ref modes, mode, IntPtr.Zero);
    if (error != 0) return "화면 정보 오류 " + error;
    byte[] get = Packet(-3, 32, path);
    error = DisplayConfigGetDeviceInfo(get);
    if (error != 0) return "배율 읽기 오류 " + error;
    int low = BitConverter.ToInt32(get, 20), now = BitConverter.ToInt32(get, 24), high = BitConverter.ToInt32(get, 28);
    byte[] set = Packet(-4, 24, path);
    BitConverter.GetBytes(Array.IndexOf(Steps, percent) + low).CopyTo(set, 20);
    error = DisplayConfigSetDeviceInfo(set);
    return "배율 단계 " + low + "~" + high + ", 처음 " + Steps[now - low] + "%, 바꾸기 결과 " + error;
}
public static uint Taskbar() {
    SetThreadDpiAwarenessContext(new IntPtr(-4));
    return GetDpiForWindow(FindWindow("Shell_TrayWnd", null));
}
'@
[Smoke.Display]::Resolution($Width, $Height)
Start-Sleep 3
[Smoke.Display]::Scale($Percent)
$want = [int](96 * $Percent / 100)
foreach ($i in 1..20) { Start-Sleep 1; if ([Smoke.Display]::Taskbar() -eq $want) { break } }
$now = [Smoke.Display]::Taskbar()
"작업 표시줄 배율: $([int]($now * 100 / 96))%"
if ($now -ne $want) { throw "배율을 $Percent%로 바꾸지 못했습니다." }
Start-Sleep 3     # 작업 표시줄이 새 배율로 자리를 다시 잡을 시간
