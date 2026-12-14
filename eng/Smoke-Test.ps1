<#
.SYNOPSIS
  Checks the main scenarios of F# Interactive (Modern) in the Exp instance of VS 2026 or later: send code,
  the menus and their access keys, a picture, the Reset question, the link that runs the cells again,
  Notebook mode, and the question before the debugger resets the session.
  Run it with Windows PowerShell 5.1 (powershell.exe) after eng\Deploy-Experimental.ps1.

  The test uses the real mouse, the keyboard and the clipboard: do not use the computer while it runs
  (about three minutes). It closes the Exp instance, starts it with "Compile for debugging" off,
  and closes it again at the end. Then its settings file is as before the test: Visual Studio can
  write the file again when it closes, and it can drop entries. The test clears the transcript of
  the window.

.PARAMETER Deploy
  Close the Exp instance, build and deploy the extension, and then run the test.

.EXAMPLE
  powershell -File eng\Smoke-Test.ps1 -Deploy
#>
[CmdletBinding()]
param([switch] $Deploy)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$probe = Join-Path $PSScriptRoot 'Probe-Interactive.ps1'
$chart = Join-Path $root 'docs\images\chart.png'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$instance = @(& $vswhere -latest -prerelease -products '*' -version '18.0' -format json | ConvertFrom-Json)[0]
$settings = Join-Path $env:LOCALAPPDATA "Microsoft\VisualStudio\$(([version]$instance.installationVersion).Major).0_$($instance.instanceId)Exp\settings.json"
$settingsCopy = Join-Path $env:TEMP 'FSharpInteractive-smoke-settings.json'

function Close-Exp {
    $vs = Get-CimInstance Win32_Process -Filter "Name='devenv.exe'" | Where-Object { $_.CommandLine -match '(?i)/rootsuffix\s+"?Exp' }
    if ($vs) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $probe -Steps close | Out-Null
        Wait-Process -Id $vs.ProcessId -Timeout 60 -ErrorAction SilentlyContinue
    }
}

# Visual Studio reads its settings file when it starts: the test changes settings only while it is closed.
Close-Exp
if (Test-Path $settings) { Copy-Item $settings $settingsCopy -Force }
if ($Deploy) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Deploy-Experimental.ps1')
    if ($LASTEXITCODE) { throw 'The deployment failed.' }
}

# Steps cannot contain commas: the probe splits on them.
function Get-Cells([string] $prefix) { foreach ($i in 1..10) { "eval:let $prefix$i = $i"; 'idle' } }

$steps = @(
    # Before VS starts: a session without debug information, so that the debugger needs a reset.
    'setting:scriptDebugging=false'

    # A known start: a new session, an empty transcript, the panels off.
    'window', 'idle', 'click:Notebook=off', 'click:Values=off', 'clear'

    # Send code.
    'eval:let smoke = 20', 'idle', 'eval:smoke + 1', 'idle', 'texts:val it', 'expect:val it: int = 21'

    # The transcript menu: standard commands with their keys, and an access key that runs an item.
    'rclick:FlowDocumentScrollViewer', 'menu:smoke-transcript-menu'
    'expect:Copy [Y] (disabled)', 'expect:Select All [A]', 'expect:Quick Find [F]', 'expect:Copy the transcript [C]', 'expect:Clear [L]'
    'keys:c', 'wait:1', 'clipboard', 'expect:val it: int = 21'

    # The keyboard in the transcript: Tab goes to the buttons of a cell, Shift+F10 opens the cell
    # menu, and Esc goes back to the transcript.
    'mclick:FlowDocumentScrollViewer', 'wait:1', 'keys:{TAB}', 'focused', 'expect:focus: Button: Run again'
    'keys:{TAB}', 'focused', 'expect:focus: Button: Edit in the input box', 'keys:+{TAB}', 'focused', 'expect:focus: Button: Run again'
    'keys:+{F10}', 'menu', 'expect:Delete the cell [D]', 'keys:{ESC}', 'keys:{ESC}', 'focused', 'expect:focus: Document'

    # A #r of a dependency manager that the session does not have gets a hint.
    'eval:#r "paket: nuget Newtonsoft.Json"', 'idle', 'texts:paket', 'expect:needs the Paket dependency manager'

    # The toolbar menu. Session 0 cannot close.
    'click:More', 'menu:smoke-toolbar-menu'
    'expect:Save the session as a script… [S]', 'expect:Save the session as a notebook… [B]', 'expect:Copy the transcript [C]'
    'expect:Reset with debugging on [R]', 'expect:New session [N]', 'expect:Settings… [T]', 'expect:Open the log [G]', 'expect:!Close the session'
    'keys:{ESC}'

    # The menu of a value. Copy as F# makes code, and an object has no code.
    'eval:let sb = System.Text.StringBuilder "x"', 'idle'
    'click:Values=on', 'wait:2', 'rclick:smoke: int = 20', 'menu:smoke-value-menu'
    'expect:Copy value [V]', 'expect:Copy name [N]', 'expect:Copy as F# [F]', 'expect:!Copy as F# [F] (disabled)', 'expect:Copy all as F# [A]'
    'expect:Insert the name into the input [I]'
    'keys:n', 'wait:1', 'clipboard', 'expect#1:smoke'
    'rclick:smoke: int = 20', 'keys:f', 'wait:1', 'clipboard', 'expect#1:let smoke = 20'
    'rclick:sb: StringBuilder = x', 'menu', 'expect:Copy as F# [F] (disabled)', 'keys:a', 'wait:1', 'clipboard'
    'expect:let smoke = 20', 'expect:// sb: StringBuilder (no F# code for this value)'
    # The keyboard in the Values panel: Up and Down go from row to row, and Shift+F10 opens the menu.
    'mclick:smoke: int = 20', 'focused', 'expect:focus: TreeItem: smoke: int = 20', 'keys:{UP}', 'focused'
    'expect:focus: TreeItem: sb: StringBuilder = x', 'keys:+{F10}', 'menu', 'expect:Copy all as F# [A]', 'keys:{ESC}', 'click:Values=off'

    # A picture and its menu.
    "eval:System.IO.File.ReadAllBytes @`"$chart`"", 'idle', 'wait:2', 'rclick:Picture', 'menu:smoke-picture-menu'
    'expect:Copy the picture [C]', 'expect:Save the picture as… [S]'
    'keys:c', 'wait:1', 'clipboard', 'expect:image 1168x1045'
) + @(Get-Cells 'q') + @(
    # Reset asks first when it removes much work. No is the default, and it keeps the values.
    'mclick:Reset', 'dialog', 'expect:The session has the values of', 'expect:No (focus)', 'dialog:No'
    'wait:1', 'eval:q10 + smoke', 'idle', 'texts:val it', 'expect:val it: int = 30'

    # Yes resets. The link runs the cells again and makes the values again.
    'mclick:Reset', 'dialog:Yes', 'wait:3', 'idle', 'names:cells again', 'expect:s)'
    'click:cells again', 'wait:3', 'idle', 'eval:q9 * smoke', 'idle', 'texts:val it', 'expect:val it: int = 180'

    # Notebook mode: the cell menu, and the link runs the cells again in their places.
    'click:Notebook=on', 'clear', 'eval:let nb1 = 1', 'idle', 'eval:let nb2 = 2', 'idle'
    'hover:let nb1 = 1', 'click:More cell commands', 'menu:smoke-cell-menu'
    'expect:Run to here [R]', 'expect:Restart and run to here [T]', 'expect:Move up [U]', 'expect:Move down [W]', 'expect:Delete the cell [D]'
    'keys:{ESC}'
    'mclick:Reset', 'wait:3', 'idle', 'click:cells again', 'wait:3', 'idle', 'eval:nb1 + nb2', 'idle'
    'texts:nb', 'expect#1:let nb1 = 1', 'expect#1:let nb2 = 2', 'texts:val it', 'expect:val it: int = 3'
    'click:Notebook=off'

    # The debugger needs a session with debug information. Before that reset, it asks.
) + @(Get-Cells 'd') + @(
    'mclick:Debug', 'dialog', 'expect:The session runs optimized code', 'expect:No (focus)', 'dialog:No'
    'wait:1', 'attached', 'expect:debugged processes: 0'
    'mclick:Debug', 'dialog:Yes', 'wait:10', 'attached', 'expect:debugged processes: 1'
    'mclick:Debug', 'wait:3', 'attached', 'expect:debugged processes: 0'
)

try {
    & $probe -Steps $steps
    $result = $LASTEXITCODE
} finally {
    # Also after a failure: the settings file as before, while VS is closed.
    Close-Exp
    if (Test-Path $settingsCopy) { Move-Item $settingsCopy $settings -Force }
    else { & powershell -NoProfile -ExecutionPolicy Bypass -File $probe -Steps 'setting:scriptDebugging=default' | Out-Null }
}
exit $result
