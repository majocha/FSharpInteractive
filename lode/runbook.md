# Runbook

The commands that the owner uses again and again. When the owner says "as usual", look here first.
Run each command from the repository root.

## Start the demo

"Start the demo" means: open the Exp instance of Visual Studio with `tests\Scripts\Demo.fsx`.

1. If the code changed since the last deploy, close the Exp instance and deploy (see below).
2. Make sure that no Exp instance runs. The owner can already have one open.
3. Start devenv with the root suffix `Exp` and the demo script:

```powershell
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$instance = @(& $vswhere -latest -prerelease -products '*' -version '18.0' -format json | ConvertFrom-Json)[0]
$devenv = Join-Path $instance.installationPath 'Common7\IDE\devenv.exe'
$running = Get-CimInstance Win32_Process -Filter "Name='devenv.exe'" | Where-Object { $_.CommandLine -match '(?i)/rootsuffix\s+"?Exp' }
if ($running) { "Exp already runs: $($running.ProcessId)" }
else { Start-Process $devenv -ArgumentList @('/RootSuffix', 'Exp', "`"$(Resolve-Path tests\Scripts\Demo.fsx)`"") }
```

The other scripts in `tests\Scripts` show one feature each, for example `Cells.fsx`,
`Pictures.fsx`, `WinForms.fsx` and `JustMyCode.fsx`.

## Build and test

```powershell
dotnet test tests\FSharp.Interactive.Host.Tests
dotnet test tests\FSharp.Interactive.Logic.Tests
dotnet build src\FSharp.Interactive.Vsix -c Debug --nologo -v minimal
```

- The VSIX build also builds the host and copies it into the VSIX.
- The Logic tests cover `src\FSharp.Interactive.Vsix\Logic\*.fs`. These files have no VS
  references, so the tests run without Visual Studio.
- No unit test covers the WPF window (`Ui\*.fs`). Check a change of the window in the Exp instance.

## Deploy to the Exp instance

```powershell
powershell -File eng\Deploy-Experimental.ps1
```

The script stops with an error when the Exp instance runs. Ask the owner before you close their
Exp instance, because the instance can contain their work.

## Check the window without the owner

- `eng\Probe-Interactive.ps1` drives the window through DTE and saves screenshots to
  `artifacts\screenshots`. Run it with Windows PowerShell 5.1. [DESIGN.md](../docs/DESIGN.md)
  (section "Testing") lists the steps.
- Use `focus` before `type:`: after `window`, the keys do not go to the input box.
- The Stop button of the toolbar has no UI Automation name, so `mclick:Stop` does not find it. Use
  the `stop` step. To check output that must end, run `texts:TEXT` two times with a `wait:` between
  them, and compare the counts.
- Give `-Steps` as one string with commas (`-Steps 'texts:,shot:a'`). PowerShell 7 makes an array
  of `'a','b'`, and the probe then reads `,` as `-Width`.
- The probe uses an Exp instance that runs. To check a start with a folder or a solution, start
  devenv yourself (`/RootSuffix Exp <folder>`), then run the probe with `texts:` and `names:`.
- A step cannot contain a comma: the probe splits `-Steps` at commas. So `type:` cannot type a
  comma. Use a test of the host for code with commas.
- `texts:` does not show the line of a notice that has a link button. Use `names:` to find the
  button, and `float:1500x1400` with `shot:` to see the line. Then `dock`.
- In the Claude desktop app, the shell of the agent can have its own private copy of
  `%LOCALAPPDATA%`. The logs and the Exp data there can be old. Run the deploy and the probe in the
  Terminal panel, and read the logs there.
- To check the values after a Reset: `eval:` a list, `reset`, `eval:` another list, `click:17 items` on
  the first one (each list with its own number of items), and `texts:earlier session`.
- `texts:` does not show the notices ("Session started", the SDK warning). Use `shot:`.
- `texts:` prints the output of a cell in view two times: as a line of the transcript and as `[text]`.
  Thus `expect#N:` after `texts:` can count too many. Count only the lines without `[text]`.
- `eval:` cannot have double quotes. Put such code in a script, and use `-Script` and `send:N`.
- To check a start that fails because a runtime is missing: copy the host folder, set the version
  of `Microsoft.WindowsDesktop.App` in its `runtimeconfig.json` to `99.0.0`, and start devenv with
  `FSHARP_INTERACTIVE_HOST` set to the copied DLL.
- The probe step `clear` clicks the Clear button and answers Yes to its question. Clear asks when the
  transcript has cells that are not saved, so a script that clears needs no `dialog` step.
- The probe cannot read the mouse cursor. To check a cursor (for example the hand on an inline
  result), bring VS to the front with `SetForegroundWindow`, put the pointer there with
  `SetCursorPos`, and compare the handle from `GetCursorInfo` with `LoadCursor(IntPtr.Zero, 32649)`
  (hand) or `32513` (I-beam). If another window covers VS, you read the cursor of that window.
- To check Fonts and Colors formats (bold) in the Exp instance, get its DTE from the Running
  Object Table (`!VisualStudio.DTE.18.0:<pid>`, as the probe does) and set
  `$dte.Properties('FontsAndColors', 'TextEditor').Item('FontsAndColorsItems').Object.Item('Keyword').Bold`.
  The change persists in the Exp instance: set it back after the check.
- `eng\Smoke-Test.ps1 -Deploy` runs about 40 checks. It uses the real mouse and keyboard for about
  three minutes, and it restarts the Exp instance. Ask the owner before you run it.

## Logs

- `%LOCALAPPDATA%\FSharpInteractive\vsix.log`: the package.
- `%LOCALAPPDATA%\FSharpInteractive\host.log`: the host processes.
- The Exp instance keeps its transcripts and history in `%LOCALAPPDATA%\FSharpInteractive\Exp`.

## Web site and release

- The site builds from `docs\` with MkDocs (`mkdocs serve` to try it). A broken link stops the CI
  build of the site.
- A release is the Release workflow in the GitHub Actions tab. The owner starts it.
