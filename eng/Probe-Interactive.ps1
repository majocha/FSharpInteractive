<#
.SYNOPSIS
  Drives F# Interactive (Modern) in the Exp instance of VS 2026 or later through DTE, and saves
  screenshots of the VS window. Deploy first (eng\Deploy-Experimental.ps1).
  Run with Windows PowerShell 5.1 (powershell.exe): it needs STA COM.

.PARAMETER Steps
  Done in order:
    window        open the F# Interactive window (Ctrl+Alt+F)
    send:N        put the caret on line N and press Alt+Enter (the declaration at the caret)
    send:A-B      select lines A to B and press Alt+Enter
    line:N        put the caret on line N and press Alt+' (the line)
    debug:A-B     select lines A to B and run Debug In Interactive
    script        Run Script in F# Interactive
    reset | stop | clear
    wait:S        wait S seconds
    idle          wait until the session is idle (the log says so), at most 60 s
    shot:NAME     save a screenshot to artifacts\screenshots\NAME.png
    focus         show F# Interactive and put the focus in its input
    texts:FILTER  print the transcript text and text elements (UI Automation; works with the screen off)
    opensln:PATH  open a solution and wait for its projects
    load:NAME     run Load into F# Interactive on the project NAME
    eval:CODE     run CODE through FSharpInteractive.Evaluate (no commas)
    cmd:NAME      run the VS command NAME, for example Edit.LineUp (goes to the focus)
    click:NAME    click the first button or toggle whose UI Automation name contains NAME
                  (click:NAME=on or =off sets a toggle to that state)
    break         wait until the debugger breaks, and say where
    go            continue in the debugger
    bp:N          add a breakpoint on line N of the script
    expr:TEXT     evaluate TEXT in the current stack frame
    locals        list the locals and arguments of the current stack frame
    closewin:CAP  close the tool window with this caption
    bpinfo        list the breakpoints, their bound locations and the last hit
    clearbp       delete all breakpoints
    attached      say how many processes the debugger has
    detach        detach the debugger from all processes
    caret:N       move the caret to line N of the script (runs nothing)
    float:WxH     float the F# Interactive window at that size (dock puts it back)
    mouse:XxY     put the mouse pointer at (X, Y) of the floating window, as in its screenshot
    drag:AxB-CxD  drag with the left button from (A, B) to (C, D) of the floating window
    dblclick:XxY  double-click at (X, Y) of the floating window
    dragfile:PATH@AxB-CxD  drag a file onto the floating window from (A, B) to (C, D); shot dragover
    keys:TEXT     press keys in the focused window (SendKeys syntax: +{ENTER} is Shift+Enter)
    type:TEXT     type the text one character at a time
    closebuiltin  close the built-in F# Interactive window
    close         close VS
.EXAMPLE
  powershell -File eng\Probe-Interactive.ps1 -Steps window,idle,send:2,send:6,idle,shot:first
#>
[CmdletBinding()]
param(
    [string] $Script,
    [string[]] $Steps = @('window', 'wait:8', 'shot:window'),
    # The VS window's size in device pixels.
    [int] $Width = 2400,
    [int] $Height = 1500
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path $PSScriptRoot -Parent
if (-not $Script) { $Script = Join-Path $root 'tests\Scripts\Demo.fsx' }
$Script = (Resolve-Path $Script).Path
$shots = Join-Path $root 'artifacts\screenshots'
New-Item -ItemType Directory -Force $shots | Out-Null
$Steps = @($Steps | ForEach-Object { $_ -split ',' } | Where-Object { $_ })

Add-Type -ReferencedAssemblies System.Drawing, System.Windows.Forms -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public static class Rot {
    [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable rot);
    [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved, out IBindCtx ctx);
    public static object Get(string displayName) {
        IRunningObjectTable rot; GetRunningObjectTable(0, out rot);
        IEnumMoniker monikers; rot.EnumRunning(out monikers);
        IBindCtx ctx; CreateBindCtx(0, out ctx);
        var moniker = new IMoniker[1];
        while (monikers.Next(1, moniker, IntPtr.Zero) == 0) {
            string name; moniker[0].GetDisplayName(ctx, null, out name);
            if (name == displayName) { object o; rot.GetObject(moniker[0], out o); return o; }
        }
        return null;
    }
}

[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleMessageFilter {
    [PreserveSig] int HandleInComingCall(int callType, IntPtr caller, int tickCount, IntPtr interfaceInfo);
    [PreserveSig] int RetryRejectedCall(IntPtr callee, int tickCount, int rejectType);
    [PreserveSig] int MessagePending(IntPtr callee, int tickCount, int pendingType);
}

public class RetryMessageFilter : IOleMessageFilter {
    [DllImport("ole32.dll")] static extern int CoRegisterMessageFilter(IOleMessageFilter filter, out IOleMessageFilter old);
    public static void Register() { IOleMessageFilter old; CoRegisterMessageFilter(new RetryMessageFilter(), out old); }
    public int HandleInComingCall(int callType, IntPtr caller, int tickCount, IntPtr interfaceInfo) { return 0; }
    public int RetryRejectedCall(IntPtr callee, int tickCount, int rejectType) { return rejectType == 2 && tickCount < 60000 ? 200 : -1; }
    public int MessagePending(IntPtr callee, int tickCount, int pendingType) { return 2; }
}

public static class Shot {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    /// Puts the mouse pointer at (x, y) in window h, as in its screenshot.
    public static void Mouse(IntPtr h, int x, int y) { RECT r; GetWindowRect(h, out r); SetCursorPos(r.Left + x, r.Top + y); }
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
    public static void Down() { mouse_event(0x0002, 0, 0, 0, IntPtr.Zero); }
    public static void Up() { mouse_event(0x0004, 0, 0, 0, IntPtr.Zero); }
    /// Drags `file` (as Explorer does) from (x1, y1) to (x2, y2) of window h with the real mouse, and
    /// saves a screenshot of h at the target before the drop.
    public static void DragFile(IntPtr h, string file, int x1, int y1, int x2, int y2, string shotPath) {
        RECT r; GetWindowRect(h, out r);
        int sx = r.Left + x1, sy = r.Top + y1, tx = r.Left + x2, ty = r.Top + y2;
        var form = new System.Windows.Forms.Form {
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new Point(sx - 30, sy - 30), Size = new Size(60, 60), TopMost = true, ShowInTaskbar = false, BackColor = Color.Orange };
        form.MouseDown += (s, e) => {
            var data = new System.Windows.Forms.DataObject(System.Windows.Forms.DataFormats.FileDrop, new string[] { file });
            form.DoDragDrop(data, System.Windows.Forms.DragDropEffects.Copy);
        };
        bool done = false;
        var t = new System.Threading.Thread(() => {
            System.Threading.Thread.Sleep(500);
            SetCursorPos(sx, sy); System.Threading.Thread.Sleep(200);
            Down(); System.Threading.Thread.Sleep(200);
            for (int i = 1; i <= 20; i++) { SetCursorPos(sx + (tx - sx) * i / 20, sy + (ty - sy) * i / 20); System.Threading.Thread.Sleep(40); }
            System.Threading.Thread.Sleep(800);
            if (shotPath != null) Save(h, shotPath);
            Up(); System.Threading.Thread.Sleep(600);
            done = true;
        });
        form.Show(); t.Start();
        while (!done) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        form.Close();
    }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    // Window sizes in device pixels: without this, Windows scales them for this process.
    public static void DpiAware() { SetProcessDPIAware(); }
    public static void Size(IntPtr h, int w, int ht) { ShowWindow(h, 9); SetWindowPos(h, IntPtr.Zero, 40, 40, w, ht, 0x0014); }
    /// The visible top-level windows of a process other than `main` (floating tool windows).
    public static System.Collections.Generic.List<IntPtr> Others(uint pid, IntPtr main) {
        var result = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            RECT r; GetWindowRect(h, out r);
            if (p == pid && h != main && IsWindowVisible(h) && r.Right - r.Left > 200 && r.Bottom - r.Top > 100) result.Add(h);
            return true;
        }, IntPtr.Zero);
        return result;
    }
    public static void Save(IntPtr h, string path) {
        RECT r; GetWindowRect(h, out r);
        using (var bmp = new Bitmap(r.Right - r.Left, r.Bottom - r.Top)) {
            using (var g = Graphics.FromImage(bmp)) {
                var dc = g.GetHdc();
                PrintWindow(h, dc, 2);
                g.ReleaseHdc(dc);
            }
            bmp.Save(path, ImageFormat.Png);
        }
    }
}
'@

[RetryMessageFilter]::Register()
[Shot]::DpiAware()
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$instance = @(& $vswhere -latest -prerelease -products '*' -version '18.0' -format json | ConvertFrom-Json)[0]
$devenv = Join-Path $instance.installationPath 'Common7\IDE\devenv.exe'
Add-Type -Path (Join-Path $instance.installationPath 'Common7\IDE\PublicAssemblies\envdte.dll')

function Wait-Until([scriptblock] $condition, [int] $seconds, [string] $what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while (-not (& $condition)) {
        if ((Get-Date) -gt $deadline) { throw "Timed out waiting for $what." }
        Start-Sleep -Milliseconds 250
    }
}

$log = Join-Path $env:LOCALAPPDATA 'FSharpInteractive\vsix.log'
$logStart = if (Test-Path $log) { (Get-Item $log).Length } else { 0 }
$vs = Get-CimInstance Win32_Process -Filter "Name='devenv.exe'" |
    Where-Object { $_.ExecutablePath -eq $devenv -and $_.CommandLine -match '(?i)/rootsuffix\s+"?Exp' } | Select-Object -First 1
if (-not $vs) {
    $p = Start-Process $devenv -ArgumentList @('/RootSuffix', 'Exp', "`"$Script`"") -PassThru
    $vsPid = $p.Id
} else {
    $vsPid = $vs.ProcessId
}
$dteVersion = "$(([version]$instance.installationVersion).Major).0"
$script:dte = $null
Wait-Until { $script:dte = [Rot]::Get("!VisualStudio.DTE.$($dteVersion):$vsPid"); $null -ne $script:dte } 180 'DTE registration'
$dte = $script:dte
if (-not $vs) {
    # The package loads in the background after the shell starts: wait for it, or the first
    # commands go to the built-in F# Interactive.
    Wait-Until {
        (Test-Path $log) -and ((Get-Item $log).Length -gt $logStart) -and
            ((Get-Content $log -Raw).Substring([int]$logStart) -match 'package initialized')
    } 120 'the package'
}
Wait-Until { (Get-Process -Id $vsPid).MainWindowHandle -ne [IntPtr]::Zero } 120 'the main window'
$hwnd = (Get-Process -Id $vsPid).MainWindowHandle
[Shot]::Size($hwnd, $Width, $Height)
Write-Host "VS $($dte.Version) (pid $vsPid)"

$document = $null
function Open-Script {
    $window = $dte.ItemOperations.OpenFile($Script)
    $script:document = $dte.ActiveDocument
    $window.Activate()
}
Open-Script

function Invoke-Command([string] $guid, [int] $id) {
    $in = $null; $out = $null
    $dte.Commands.Raise($guid, $id, [ref] $in, [ref] $out)
}

$stdCmds11 = '{D63DB1F0-404E-4B21-9648-CA8D99245EC3}'
$fsiCmdSet = '{0be3b0d7-4fc2-45bf-a168-957e8a8834d0}'
$interactiveCmdSet = '{8B9BF77B-AF94-4588-8847-2EB2BFFD29EB}'
$ourCmdSet = '{3f0c9a6e-7d2b-4c1e-9b8a-5e4d3c2b1a09}'
$stdCmds2K = '{1496A755-94DE-11D0-8C3F-00C04FC2AAE2}'

function Select-Lines([int] $first, [int] $last) {
    $script:document.Activate()
    $selection = $script:document.Selection
    $selection.GotoLine($first, $false)
    if ($last -gt 0) {
        $selection.MoveToLineAndOffset($last, 1, $true)
        $selection.EndOfLine($true)
    }
}

function Wait-Idle {
    # The session logs each state change ("state Busy", "state Ready").
    Start-Sleep -Milliseconds 500
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        $last = @(Get-Content $log -Tail 40 -ErrorAction SilentlyContinue | Where-Object { $_ -match ' state ' }) | Select-Object -Last 1
        if ($last -and ($last -match 'state (Ready|Stopped)')) { return }
        Start-Sleep -Milliseconds 300
    }
    Write-Warning 'The session did not become idle in 60 s.'
}

foreach ($step in $Steps) {
    Write-Host "> $step"
    switch -Regex ($step) {
        '^window$' { Invoke-Command $fsiCmdSet 0x101 }
        '^send:(\d+)$' { Select-Lines ([int]$Matches[1]) 0; Invoke-Command $stdCmds11 0x18 }
        '^send:(\d+)-(\d+)$' { Select-Lines ([int]$Matches[1]) ([int]$Matches[2]); Invoke-Command $stdCmds11 0x18 }
        '^line:(\d+)$' { Select-Lines ([int]$Matches[1]) 0; Invoke-Command $stdCmds11 0x19 }
        '^debug:(\d+)-(\d+)$' { Select-Lines ([int]$Matches[1]) ([int]$Matches[2]); Invoke-Command $interactiveCmdSet 0x01 }
        '^script$' { $script:document.Activate(); Invoke-Command $ourCmdSet 0x0103 }
        '^detach$' { $dte.Debugger.DetachAll() }
        '^caret:(\d+)$' { Select-Lines ([int]$Matches[1]) 0 }
        '^reset$' { Invoke-Command $stdCmds11 0x1B }
        '^stop$' { Invoke-Command $stdCmds11 0x1A }
        '^clear$' { Invoke-Command $ourCmdSet 0x0107 }
        '^wait:(\d+)$' { Start-Sleep -Seconds ([int]$Matches[1]) }
        '^idle$' { Wait-Idle }
        '^shot:(.+)$' {
            $path = Join-Path $shots "$($Matches[1]).png"
            [Shot]::Save($hwnd, $path)
            Write-Host "  $path"
            $n = 1
            foreach ($other in [Shot]::Others([uint32]$vsPid, $hwnd)) {
                $otherPath = Join-Path $shots "$($Matches[1])-$n.png"
                [Shot]::Save($other, $otherPath)
                Write-Host "  $otherPath"
                $n++
            }
        }
        '^mouse:(\d+)x(\d+)$' {
            # The pointer at a point of the floating F# Interactive window (else VS), as in its screenshot.
            $target = @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd) | Select-Object -First 1
            [Shot]::Mouse($target, [int]$Matches[1], [int]$Matches[2])
            Start-Sleep -Milliseconds 300
        }
        '^drag:(\d+)x(\d+)-(\d+)x(\d+)$' {
            # Press at the first point of the floating window, move in steps to the second, release.
            $target = @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd) | Select-Object -First 1
            $x1 = [int]$Matches[1]; $y1 = [int]$Matches[2]; $x2 = [int]$Matches[3]; $y2 = [int]$Matches[4]
            [Shot]::Mouse($target, $x1, $y1); Start-Sleep -Milliseconds 200
            [Shot]::Down(); Start-Sleep -Milliseconds 100
            foreach ($i in 1..10) { [Shot]::Mouse($target, $x1 + ($x2 - $x1) * $i / 10, $y1 + ($y2 - $y1) * $i / 10); Start-Sleep -Milliseconds 40 }
            [Shot]::Up(); Start-Sleep -Milliseconds 300
        }
        '^dragfile:(.+)@(\d+)x(\d+)-(\d+)x(\d+)$' {
            # Drag a file from Explorer's point of view onto the floating window; a screenshot before the drop.
            $target = @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd) | Select-Object -First 1
            $path = Join-Path $shots "dragover.png"
            [Shot]::DragFile($target, $Matches[1], [int]$Matches[2], [int]$Matches[3], [int]$Matches[4], [int]$Matches[5], $path)
            Write-Host "  $path"
        }
        '^clickat:(\d+)x(\d+)$' {
            $target = @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd) | Select-Object -First 1
            [Shot]::Mouse($target, [int]$Matches[1], [int]$Matches[2]); Start-Sleep -Milliseconds 200
            [Shot]::Down(); [Shot]::Up(); Start-Sleep -Milliseconds 300
        }
        '^dblclick:(\d+)x(\d+)$' {
            $target = @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd) | Select-Object -First 1
            [Shot]::Mouse($target, [int]$Matches[1], [int]$Matches[2]); Start-Sleep -Milliseconds 200
            [Shot]::Down(); [Shot]::Up(); Start-Sleep -Milliseconds 60; [Shot]::Down(); [Shot]::Up(); Start-Sleep -Milliseconds 300
        }
        '^float:(\d+)x(\d+)$' {
            # A docked window's size cannot be set; a floating one's can.
            $window = $dte.Windows.Item('{6b1e3c55-4a8f-4a52-9d3e-2f7b9a8c1d40}')
            $window.IsFloating = $true
            $window.Width = [int]$Matches[1]
            $window.Height = [int]$Matches[2]
        }
        '^closefsi$' { $dte.Windows.Item('{6b1e3c55-4a8f-4a52-9d3e-2f7b9a8c1d40}').Close(2) }
        '^dock$' { $dte.Windows.Item('{6b1e3c55-4a8f-4a52-9d3e-2f7b9a8c1d40}').IsFloating = $false }
        '^break$' {
            # dbgBreakMode = 2
            Wait-Until { $dte.Debugger.CurrentMode -eq 2 } 60 'a break in the debugger'
            $frame = $dte.Debugger.CurrentStackFrame
            $active = $dte.ActiveDocument
            Write-Host "  break: $($frame.FunctionName) in $($active.Name) line $($active.Selection.ActivePoint.Line)"
        }
        '^go$' { $dte.Debugger.Go($false) }
        '^jmc:(on|off)$' {
            # Just My Code (Tools > Options > Debugging > General).
            $dte.Properties('Debugging', 'General').Item('EnableJustMyCode').Value = ($Matches[1] -eq 'on')
            Write-Host "  Just My Code: $($dte.Properties('Debugging', 'General').Item('EnableJustMyCode').Value)"
        }
        '^bp:(\d+)$' { $dte.Debugger.Breakpoints.Add('', $Script, [int]$Matches[1]) | Out-Null }
        '^texts:(.*)$' {
            # The text of the window's UI Automation tree (works when the screen is off). With a
            # filter, only the lines that contain it.
            $filter = $Matches[1]
            $all = New-Object System.Collections.Generic.List[string]
            foreach ($h in @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd)) {
                $rootElement = [System.Windows.Automation.AutomationElement]::FromHandle($h)
                $viewers = $rootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ClassNameProperty), 'FlowDocumentScrollViewer'))
                foreach ($v in $viewers) {
                    foreach ($d in $v.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                        $pattern = $null
                        if ($d.TryGetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern, [ref] $pattern)) {
                            $all.AddRange([string[]]($pattern.DocumentRange.GetText(-1) -split "`r?`n"))
                            break
                        }
                    }
                }
                foreach ($t in $rootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text))) {
                    if ($t.Current.Name) { $all.Add("[text] " + $t.Current.Name) }
                }
            }
            foreach ($line in $all) { if (-not $filter -or $line -like "*$filter*") { Write-Host "  | $line" } }
        }
        '^opensln:(.+)$' {
            $dte.Solution.Open($Matches[1])
            # The project system loads projects after Open returns.
            $deadline = (Get-Date).AddSeconds(60)
            while ((Get-Date) -lt $deadline -and $dte.Solution.Projects.Count -eq 0) { Start-Sleep -Milliseconds 500 }
            Start-Sleep -Seconds 5
        }
        '^ping$' {
            # A DTE call runs on the UI thread of Visual Studio: its time shows if the UI thread is free.
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $state = $dte.Solution.SolutionBuild.BuildState
            Write-Host "  ping: $($sw.ElapsedMilliseconds) ms, build state $state"
        }
        '^load:(.+)$' { $dte.ExecuteCommand('FSharpInteractive.LoadProject', $Matches[1]) }
        '^eval:(.+)$' { $dte.ExecuteCommand('FSharpInteractive.Evaluate', $Matches[1]) }
        '^cmd:(.+)$' { $dte.ExecuteCommand($Matches[1]) }
        '^focus$' { Invoke-Command $fsiCmdSet 0x101 }
        '^type:(.+)$' {
            # Type the text one character at a time, as a person does (completion lists can open).
            Add-Type -AssemblyName System.Windows.Forms
            foreach ($c in $Matches[1].ToCharArray()) {
                $k = if ('+^%~(){}[]'.Contains($c)) { "{$c}" } else { "$c" }
                [System.Windows.Forms.SendKeys]::SendWait($k); Start-Sleep -Milliseconds 90
            }
            Start-Sleep -Milliseconds 400
        }
        '^keys:(.+)$' {
            # Real key presses into the focused window, in SendKeys syntax: +{ENTER} is Shift+Enter.
            Add-Type -AssemblyName System.Windows.Forms
            [System.Windows.Forms.SendKeys]::SendWait($Matches[1]); Start-Sleep -Milliseconds 400
        }
        '^click:(.+)$' {
            # The first element that can be clicked and whose UI Automation name (its text or
            # accessible name) contains NAME. Floating windows first: the main window's tree is large.
            # click:NAME=on and click:NAME=off set a toggle to that state; they do nothing if it is already there.
            $name = $Matches[1]
            $want = $null
            if ($name -match '^(.+)=(on|off)$') { $name = $Matches[1]; $want = $Matches[2] }
            $clicked = $false
            $condition = New-Object System.Windows.Automation.OrCondition `
                (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::IsInvokePatternAvailableProperty), $true),
                (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::IsTogglePatternAvailableProperty), $true)
            foreach ($h in @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd)) {
                $rootElement = [System.Windows.Automation.AutomationElement]::FromHandle($h)
                # An element with the exact name first, then one whose name contains NAME.
                $all = @($rootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition))
                $ordered = @($all | Where-Object { $_.Current.Name -eq $name }) + @($all | Where-Object { $_.Current.Name -ne $name -and $_.Current.Name -like "*$name*" })
                foreach ($element in $ordered) {
                    $pattern = $null
                    if ($element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $pattern)) {
                        $isOn = $pattern.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On
                        if (-not $want -or ($want -eq 'on') -ne $isOn) { $pattern.Toggle() }
                        $clicked = $true; break
                    }
                    if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref] $pattern)) { $pattern.Invoke(); $clicked = $true; break }
                }
                if ($clicked) { break }
            }
            if (-not $clicked) { throw "No element named like '$name' that can be clicked." }
        }
        '^expand:(.+)$' {
            # Opens the submenu (or another element that expands) whose name is NAME.
            $name = $Matches[1]
            $condition = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::IsExpandCollapsePatternAvailableProperty), $true
            $expanded = $false
            foreach ($h in @([Shot]::Others([uint32]$vsPid, $hwnd)) + @($hwnd)) {
                $rootElement = [System.Windows.Automation.AutomationElement]::FromHandle($h)
                $match = @($rootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)) | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1
                if ($match) { $match.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); $expanded = $true; break }
            }
            if (-not $expanded) { throw "Nothing named '$name' expands." }
        }
        '^tab:(.+)$' {
            # Selects the tab (a tool window in a tab group) whose name is NAME.
            $name = $Matches[1]
            $condition = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::IsSelectionItemPatternAvailableProperty), $true
            $selected = $false
            foreach ($h in @($hwnd) + @([Shot]::Others([uint32]$vsPid, $hwnd))) {
                $rootElement = [System.Windows.Automation.AutomationElement]::FromHandle($h)
                # The exact name, else a name that contains NAME.
                $all = @($rootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition))
                $match = @($all | Where-Object { $_.Current.Name -eq $name }) + @($all | Where-Object { $_.Current.Name -like "*$name*" }) | Select-Object -First 1
                if ($match) {
                    $match.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                    $selected = $true
                }
                if ($selected) { break }
            }
            if (-not $selected) { throw "No tab named '$name'." }
        }
        '^expr:(.+)$' {
            $e = $dte.Debugger.GetExpression($Matches[1], $true, 3000)
            Write-Host "  $($Matches[1]) -> valid $($e.IsValidValue): $($e.Type) = $($e.Value)"
        }
        '^locals$' {
            $frame = $dte.Debugger.CurrentStackFrame
            if (-not $frame) { Write-Host "  no current stack frame" }
            else {
                Write-Host "  frame: $($frame.FunctionName), $($frame.Locals.Count) locals, $($frame.Arguments.Count) arguments"
                foreach ($l in $frame.Locals) { Write-Host "    local $($l.Name): $($l.Type) = $($l.Value)" }
                foreach ($l in $frame.Arguments) { Write-Host "    argument $($l.Name): $($l.Type) = $($l.Value)" }
            }
        }
        '^closewin:(.+)$' {
            $caption = $Matches[1]
            foreach ($w in @($dte.Windows)) {
                # Some windows have no Caption that COM can read.
                $c = try { $w.Caption } catch { $null }
                if ($c -eq $caption) { $w.Close() }
            }
        }
        '^bpinfo$' {
            $last = $dte.Debugger.BreakpointLastHit
            if ($last) { Write-Host "  last hit: line $($last.FileLine) (parent line $($last.Parent.FileLine)), $($last.FunctionName)" }
            foreach ($b in $dte.Debugger.Breakpoints) {
                Write-Host "  breakpoint line $($b.FileLine), $($b.Children.Count) bound"
                foreach ($c in $b.Children) { Write-Host "    bound: line $($c.FileLine) col $($c.FileColumn) enabled $($c.Enabled) $($c.FunctionName)" }
            }
        }
        '^clearbp$' {
            $breakpoints = $dte.Debugger.Breakpoints
            for ($i = $breakpoints.Count; $i -ge 1; $i--) { $breakpoints.Item($i).Delete() }
        }
        '^attached$' {
            $count = $dte.Debugger.DebuggedProcesses.Count
            Write-Host "  debugged processes: $count, mode $($dte.Debugger.CurrentMode)"
        }
        '^closebuiltin$' {
            try {
                $builtIn = $dte.Windows.Item('{dee22b65-9761-4a26-8fb2-759b971d6dfc}')
                $builtIn.Close([EnvDTE.vsSaveChanges]::vsSaveChangesNo)
            } catch { Write-Host '  no built-in window' }
        }
        '^windows$' {
            # The F# Interactive windows (one for each session): title and whether it shows.
            foreach ($w in @($dte.Windows)) {
                try { $caption = $w.Caption; $kind = $w.ObjectKind } catch { continue }
                if ($kind -ieq '{6b1e3c55-4a8f-4a52-9d3e-2f7b9a8c1d40}') { Write-Host "  window '$caption' visible=$($w.Visible)" }
            }
        }
        '^activate:(.+)$' {
            $name = $Matches[1]
            $w = $null
            foreach ($candidate in @($dte.Windows)) { try { if ($candidate.Caption -eq $name) { $w = $candidate } } catch { } }
            if ($w) { $w.Activate() } else { Write-Warning "No window '$name'." }
        }
        '^close$' { $dte.Quit() }
        default { throw "Unknown step '$step'." }
    }
}
