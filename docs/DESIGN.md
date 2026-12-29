# Design of F# Interactive (Modern)

This document tells how the extension works and why. The README tells what the extension does.

## Parts

| Part | Folder | Runs in |
| --- | --- | --- |
| The host | `src/FSharp.Interactive.Host` | A separate .NET process (`net10.0`) |
| The VS package | `src/FSharp.Interactive.Vsix` | devenv (.NET Framework 4.8) |
| The protocol | `src/Shared/Protocol.fs` | Linked into the two projects |

The two projects compile the same `Protocol.fs` file. Thus the messages on the two sides are always the same.

## The host process

### Why a separate process

- **.NET, not .NET Framework.** devenv runs on .NET Framework. Scripts must run on .NET, as `dotnet fsi` does. Only a separate process can do this.
- **Isolation.** A script that crashes, uses too much memory or loads conflicting assemblies stops only the host. VS continues to operate.
- **Restart.** Reset kills the process and starts a new one. This is the only full reset of the loaded assemblies and static state.
- **Interrupt.** Each submission runs under `System.Runtime.ControlledExecution.Run`. Stop cancels its token, and the runtime stops code that never returns. Stop also calls `Async.CancelDefaultToken`: an async that the code started runs on the thread pool, which `ControlledExecution` does not stop. This also cancels asyncs of earlier cells that use the default token. The cancellation runs code of the user (`finally`, `Async.OnCancel`), so it has its own thread, and Stop does not wait for that code. `ControlledExecution` is available only on .NET. A Stop that comes after `fsi/execute` but before the code starts (the submission waits, or changes the folder) is kept, and the code does not start.
- **Environment.** The window removes the MSBuild variables of VS (`MSBuild*`, `MSBUILD_EXE_PATH`, `VSINSTALLDIR`, `VisualStudioVersion`) from the host environment. Thus `#r "nuget: ..."` uses the MSBuild of the .NET SDK.

### Inside the host

`Session.fs` contains `HostSession`. It holds one `FsiEvaluationSession` from FSharp.Compiler.Service.

- The session runs with `--noninteractive --nologo --gui-` and the user arguments. With `--noninteractive`, the session does not use `ControlledExecution` itself. The host uses it, and calls to it cannot be nested.
- Evaluation runs on one STA thread, in submission order. Between submissions, the thread dispatches window messages (`Desktop.fs`), so a WinForms window stays alive. After each message, it examines the queue of submissions. A form that always draws again always has one more message, and the next submission must start.
- Completion, Quick Info and checks run on a second thread. Thus they answer while a submission runs. No lock is necessary, also when the submission has a `#r`. Each check makes its own copy of the compiler configuration, whose lists are immutable, and the compiler has a lock for its tables of assemblies. `ReferenceRaceTests.fs` checks the input without a pause while `#r` runs.
- A third thread checks each submission for the colors of its names (`ExecuteResult.colors`). The colors must come from the session as it is before the run. After the run, the check sees the names that the code itself declares. The check reads the state of the session when it starts, and the session changes its state only after the code ran. Thus the code starts when the check has started, and the two run at the same time. The result waits up to 2 seconds after the run for the colors. When the check of earlier code still runs, the code waits 100 ms and then runs without colors.
- For the colors check, the lines `#r "nuget: ..."` and `#i "nuget: ..."` become empty lines. A check of these lines resolves the packages again, and that takes seconds.
- The host evaluates `do ()` and asks for one completion list at startup. This makes the first real submission and the first completion list faster.
- Startup files (`--use:`, `--load:`) do not run in a hosted session. The host runs them itself after it creates the session.
- When code comes from a file, the host adds a `# <line> "<path>"` directive before the code. Thus diagnostics and debug information point to the script lines.

`ConsoleCapture.fs` replaces `Console.Out`, `Console.Error` and `Console.In`:

- `OutputChannel` collects console text and sends it in batches, at most every 40 ms. Each batch is one or more `window/output` requests of at most 64 K characters, each with a `sequence` number. The sender thread waits for the reply to each request, and the window replies when it has room (see "Flow control of the output"). When 1 MB of text waits, a write of the program waits too. So a program that writes without end runs only as fast as the window shows its output.
- `EchoWriter` collects the text that F# Interactive prints for declarations (`val x: int = 1`). This text goes into the result as `echo`, not into the console output.
- `WindowReader` asks the window for a line (`window/readLine`) when the program reads `Console.In`. When no cell runs (a background thread reads), the window gives no line. That ends only this read: the next read asks the window again. The evaluation thread waits while another thread sends the request, because an interrupt can stop the evaluation thread.

`Values.fs` keeps the values that the window shows in a registry, under integer handles. The window uses a handle to expand a value or to show it as a table. The registry has a size limit. Each host process starts its handles at 1 again, so a handle is correct only for the process that gave it. Before the window uses a handle of a cell, it compares `Cell.Generation` with the generation of the session (`SessionManager.HasValuesOf`). For a cell of an earlier process, the window shows only the rows, tables, charts and pictures that it already has.

### How the window starts the host and connects

`HostConnection.start` does these steps:

1. It finds `dotnet.exe`: first `DOTNET_ROOT`, then Program Files, then `PATH`.
2. It makes a pipe name `fsi-<guid>`.
3. It starts `dotnet FSharp.Interactive.Host.dll --pipe:<name> --parent:<devenv pid> -- <fsi options>`.
4. It connects a `NamedPipeClientStream` to the pipe. The time limit is 60 s. If the process stops first, the error shows the stderr of the process. When a runtime that the host needs is missing (the host needs `Microsoft.NETCore.App` and `Microsoft.WindowsDesktop.App`), dotnet.exe writes the framework and a download link to stderr. `Logic/MissingRuntime.fs` finds them, and the notice shows one line with a **Download** link. The window opens only the `https://aka.ms/dotnet-core-applaunch` link from that text, else the general .NET download page. A missing dotnet.exe gives the same kind of notice.
5. It starts JSON-RPC (StreamJsonRpc, `JsonMessageFormatter`, `HeaderDelimitedMessageHandler`) on the pipe.

The host is the pipe server. It creates the pipe with `PipeOptions.CurrentUserOnly`, so no other user can connect and run code. The host creates the F# session while it waits for the connection. The host watches the devenv process and stops when devenv stops. The environment variable `FSHARP_INTERACTIVE_HOST` can point to a different host DLL for development.

### The F# language of the folder's SDK

The host has its own FSharp.Compiler.Service, so `global.json` does not select its compiler. Before a start, `HostConnection.sdkLanguage` runs `dotnet --version` and `dotnet fsi --langversion:?` in the session's folder. The second command gives the default language of the SDK's compiler, for example `10.0 (Default)` for SDK 10.0.405, whose compiler also knows 11.0. The FSharp.Core version of the SDK does not tell the language: SDK 10.0.405 has FSharp.Core 10.1. `Logic/SdkLanguage.fs` then decides:

- An older SDK language: the session gets `--langversion:<that version>`, and the start notice shows "F# 10.0 of SDK 10.0.405". `SessionManager.Info` then has this version in `languageVersion`, so the status shows it too. Thus code that runs in the session also builds.
- The same language: nothing changes.
- A newer SDK language, or an SDK that is not installed: no argument, because the host's compiler stops at a version that it does not know. The window shows a warning one time.
- A `--langversion` in the user's options: nothing changes. The user's choice wins.

The look-up takes about 0.3 to 0.6 s. The result is kept for each `global.json` (path and time of change), and for the folders without one. A missing SDK, a missing `dotnet` and a time-out are not kept (`SdkLanguage.ofOutputs`), so Reset is sufficient after the user installs the SDK. A solution or folder change starts the look-up, so the next start does not wait, and Fast Reset stays fast. The spare process has the language argument too: a start with a different SDK language does not use it. The runtime is not the SDK's runtime: the host runs on the newest .NET (`RollForward=LatestMajor`).

## The protocol

Methods are in `Protocol.Methods`. Lines are 1-based and columns are 0-based, as in the F# compiler.

This protocol is not the JSON-RPC server mode of `dotnet fsi` ([dotnet/fsharp#20396](https://github.com/dotnet/fsharp/pull/20396)). The two use the same transport, and some method names are the same, but the messages are different. The server of `dotnet fsi` has six methods: initialize, execute, executeFile, setPaths, interrupt and shutdown. It is internal to fsi, so a host cannot add methods to it. Completion, Quick Info, checks, the compiler colors, the Values panel, pictures, charts, console input and Stop with `ControlledExecution` need code next to the `FsiEvaluationSession`. Thus the extension has its own host.

Requests from the window to the host:

| Method | Purpose |
| --- | --- |
| `fsi/initialize` | Waits for the session. Returns the process ID, runtime, compiler and language versions, startup output. |
| `fsi/execute` | Runs an `ExecuteRequest`. Returns an `ExecuteResult`. |
| `fsi/interrupt` | Stops the running submission. |
| `fsi/complete`, `fsi/completionDetail` | Completion list, and the tooltip of one item. |
| `fsi/quickInfo` | Signature and documentation at a position. |
| `fsi/signatureHelp` | The signatures of the call whose arguments the caret is in. |
| `fsi/check` | Diagnostics and the compiler's colors of names for the input text (`CheckResult`). |
| `fsi/variables` | The values of the session. |
| `fsi/expand`, `fsi/table` | The rows of a value, or a value as a table, by handle. |
| `fsi/shutdown` | Ends the connection. |

Messages from the host to the window:

- `window/output` (request): console text, with `stream` ("out" or "err") and `sequence` (1, 2, 3, ...). The reply has no value: it tells the host that the window has room for more output.
- `window/readLine` (request): the program reads a line from standard input.

### Flow control of the output

Output without flow control does not work. When the output was a notification, the host sent text as fast as the program wrote it, and the window posted each part to the dispatcher at Normal priority. With a loop such as `while true do printf "x "`, the dispatcher queue was never empty. Input has a lower priority than Normal, so the window did not get the click on Stop.

The window puts each part in a buffer (`SessionManager.OnOutput`), and one drain at a time (`drainOutput`) moves the buffer into the cells at Background priority, after input. When the buffer has more than 256 K characters, the reply to `window/output` waits for the drain. The host sends the next part only after the reply. So the buffer of the window, the dispatcher queue and the buffer of the host each have a limit.

The drain calls the handlers of a cell in `try`/`with`. A handler that throws must not stop the reply to the host, because the program would wait for good.

### Why `outputSequence` exists

Output messages and replies use the same pipe, and the window shows output after a drain at Background priority. Then the result of a cell can arrive before its last console output. The output then goes to the wrong cell or comes after the result.

To prevent this, the host flushes the output before it replies. It puts the sequence number of the last output message in `ExecuteResult.outputSequence`. The window compares this number with the last sequence number that it received. If the number is higher, the window waits for the missing output, for a maximum of 2 s. Then it completes the cell.

## The window

### Session and cells

`SessionManager` (`Session.fs`) owns the host connection and the state of the session. `SessionCells` (`Logic/SessionCells.fs`) has the transcript, the queue of submissions and their rules: the order, the run numbers, the batches, the generation, and which cells have values in the current process. `SessionCells` knows no process, no thread and no window, so unit tests cover these rules. `SessionManager` takes the next cell from it (`Take`), sends the code to the host, and gives the result back (`Complete`). Both run on the UI thread. The notifications of the host (output, a request for input, the end of the process) come on other threads: `SessionManager` posts them to the WPF dispatcher at Normal priority. Each submission is a `Cell`. A cell has one of these states:

- `Queued`: waits for the session.
- `Running`: the host runs it.
- `Succeeded`, `Failed`, `Cancelled`: finished.

The session states are `Stopped`, `Starting`, `Ready` and `Busy`. The session starts when the first code is sent. A `generation` counter increments on each start and Reset. The window ignores events from an earlier generation. Each cell gets the next run number. Clear and Reset do not change the numbers, with one exception: when the transcript is empty and no cell ran in the current process, the numbers start at 1 again. So Reset and Clear together, in either order, start a new transcript at `[1]`. Clear alone keeps the numbers, because the process keeps the values of the old cells. When the host process stops, the running cell fails, the queued cells are cancelled, and a notice shows in the transcript. The next code starts a new session.

An `Origin` records the file and the lines of code that come from an editor. `Editor/SourceLinks.fs` keeps a tracking span for each send in the properties of the text buffer. When the buffer changes, it moves the lines of the `Origin` (`Origin.MoveTo`), and the cell view shows the new lines (`Origin.Moved`). Run again in the window uses the same `Origin` object, so its lines follow the file too. The buffer keeps the last 500 links. The origins do not keep the buffer.

Clear asks first when the transcript has cells with code and it changed after the last Save as Script or Save as Notebook (`SessionManager.HasUnsavedWork`). The setting `confirmReset` turns off this question and the Reset question.

### Transcript

The transcript is a `FlowDocument` in a `FlowDocumentScrollViewer`. `CellView.fs` makes one section for each cell. A section contains the header, the colored code, the console output, an input request, the diagnostics, the exception and the values. `Logic/Terminal.fs` interprets ANSI colors, carriage return and backspace in console output. `TerminalText` keeps a line longer than 1000 characters as rows of 1000 characters (`maxColumns`, `Wraps`): output without line breaks must not make one row without end. The limit of kept rows then applies, and an update draws only the current row again. The view, the copy, the saved transcript and "Open in an editor" join the rows of a line without a break. A long output shows its last `maxOutputLines` lines, as a terminal does, and at most `maxOutputLines` × 80 characters, because the layout of a long paragraph takes time at each update. When one line is longer than that, its start goes, down to three quarters of the limit, so the text on view does not move at each update. `TerminalText.Breaks` counts the complete lines, so the notice above the output counts lines, not rows. Each line after the first starts with its line break, so the view can drop its first line with the text up to the first break of a run. When more new lines arrive in one update than the view shows, the view starts again from the last lines and does not make the others. The box for the program's input takes the focus only when the focus is in the window already: code sent from an editor leaves the focus in the editor. The code has the colors of the lexer. The compiler's colors of names come with the result of the cell, and then the code shows again with them (`Logic/Coloring.fs`). A compiler color replaces the lexer color, also in a string (the `%d` of a format). `Palette.fs` uses the fonts, classification colors and classification formats of the editor, and follows theme changes. A format is the typeface (family, weight, italic, stretch), the decorations and the background of a classification. So bold and italic from Fonts and Colors, and the weights of a variable font that an extension sets, show in the transcript and the Values panel. A change of the formats (`Palette.FormatsChanged`) draws the code, the output and the result of each cell again, because a weight is not a brush that can change in place. The window also uses the editor options `TextView/TextFormattingMode` and `TextView/TextRenderingMode`. For each compiler kind, it uses the classification that the F# editor uses, for example `FSharp.Function` or `class name`. A theme change sets the colors of the palette brushes in place, so text that the window already shows changes too. WPF freezes a brush that a template gets through a resource (`fsi.*` in a `ControlTemplate`), and then nothing can change its color. So the `Color` of each palette brush has a binding to a source brush, and a theme change sets the source. WPF cannot freeze a brush that has a binding.

### Input editor

The input box (`Ui/InputEditor.fs`) is a real VS text view. It has its own content type `FSharpInteractive` (based on `code`) and the text view role `FSharpInteractiveInput`. These MEF parts apply to the content type:

- `InputClassifier`: colors from a small lexer (`Logic/Lexer.fs`) mapped to the standard classifications, with the compiler's colors of names over them (`Logic/Coloring.fs`, as in the transcript). The names come from the same check as the errors (`fsi/check`, 500 ms after the last key press, also for unfinished input). `InputNames` keeps them as tracking spans, so they follow the edits until the next check. A name whose text changed loses its color, because it can be another name now. The compiler can give a function the span of its full name (`List.map`, 0-8) over the span of its module (`List`, 0-4), so `Coloring.offsets` keeps the rest after the dot.
- `InputSmartIndent`: indentation from `Logic/Submission.fs`.
- Completion and Quick Info (`Editor/Completion.fs`): the session's own compiler answers. Thus it knows all declarations, references and `open`s of the session. The host answers on one language service thread, in order. A request that the editor cancelled before its turn does not run (the host methods take the `CancellationToken` of StreamJsonRpc).
- Signature help (`Editor/SignatureHelp.fs`): `(`, `,`, `)` and a space start `fsi/signatureHelp`. The host finds a method call with `FindParameterLocations` and `GetMethods` (all overloads). Without arguments and without a closing parenthesis (`Math.Max(`), the parser does not see a call, so the host asks again with a `)` at the caret. Else it finds an F# function application with `TryRangeOfFunctionOrMethodBeingApplied`, and its curried parameters from the symbol. `GetAllArgumentsForFunctionApplicationAtPosition` needs the start of the function's name, not the caret. The editor's signature help source is synchronous, so the window keeps the answer on the view and then starts the session (`TriggerSignatureHelp`) or updates it (`Recalculate`). An answer without signatures closes it. The input box handles Up, Down and Esc while it is open.
- History (`Logic/History.fs`, 500 entries): Up and Down at the first or last line. Up with typed text finds older inputs that start with that text.

By default (as in notebooks), Enter adds a line and Shift+Enter runs. Enter also runs when the code before the caret ends with `;;` and only white space follows (`Submission.endsWithRun`). With the setting "Enter runs complete input", Enter runs the input when `Logic/Submission.fs` finds it complete, and Shift+Enter adds a line. Ctrl+Enter always runs. The window uses the command UI context of the text editor, so the editor key bindings apply.

### Values panel

The Values panel (toolbar button **Values**) shows `fsi/variables` as a tree (`Ui/ValueTree.fs`). A row gets its children from `fsi/expand` when it opens. A collection of records can show as a table (`fsi/table`). Each value comes with its F# code (`ValueInfo.code`, `Values.code` in the host) for **Copy as F#**. The preview text is short and stops after some items, so the host writes the code separately. The code has a limit of 20,000 characters, and a limit for the number of values in it, because the host makes it for each row that it sends. The values in the result of a cell (`ExecuteResult.values`) have no code, because their lines have no **Copy as F#**.

A cell that ends raises more than one event, but the panel asks for the values one time, after the UI thread finishes its current work. The host reads the values of each request on a thread of its own, so replies can come in a different order. Only the reply to the newest request shows.

### Inline results

`Editor/InlineResults.fs` adds two adornment layers to F# editors. After code is sent from an editor, the sent block flashes once. When the cell finishes, a chip at the end of the block shows the result, the error or the exception. The setting `inlineResults` turns this off.

- The chip is made again only when its cell or its session changes. A layout (each key press, each scroll) only moves it. For output, the chip reads only the first lines and the tooltip only the last 40 lines (`TerminalText.PlainLines`), so a long output does not slow down typing.
- The chip follows a new run of the same block from the window: a run in place (`CellReplaced`), or a new cell with the same code and the same origin (Run again, or the link after a reset).
- When the values are not in the session (`Cell.Generation` is not the session generation, or the session closed), the chip is dim and shows "earlier session".
- A cancelled cell shows "stopped" when it started to run (`Cell.WasStarted`), else "not run". The cell bar uses the same words.
- The chip is a link only while a transcript has its cell (`Sessions.ofCell`, at each hover and click). It handles the press and the release of the mouse button, so a click does not move the caret. The window then scrolls to the cell and highlights it for a moment (`CellView.Flash`).

## Takeover of the built-in commands

`Commands.fs` registers a priority command target (`IVsRegisterPriorityCommandTarget`). This target gets commands before the built-in F# Interactive. It handles these commands (IDs in `Commands.Ids`):

| Command | Group | ID | Condition |
| --- | --- | --- | --- |
| Execute selection (Alt+Enter) | `VsStd11` | `0x18` | An F# editor is active |
| Execute line (Alt+') | `VsStd11` | `0x19` | An F# editor is active |
| Interrupt | `VsStd11` | `0x1A` | |
| Restart (Reset) | `VsStd11` | `0x1B` | |
| Open window (Ctrl+Alt+F) | `FsiPackageCmdSet` | `0x101` | |
| Debug selection | `InteractiveCmdSet` | `0x01` | An F# editor is active |

The target handles these commands only when the setting `replaceBuiltIn` is on. In other cases, it returns `OLECMDERR_E_NOTSUPPORTED`, and the built-in F# Interactive gets the command. When `replaceBuiltIn` is off, the extension's own menu items (`FSharpInteractive.vsct`, command set `3f0c9a6e-...`) show in F# editors.

### Menus of the window

The menus of the window (the toolbar ⋯ menu, the cell ⋯ menu, and the menus of the transcript, a picture and a value) are context menus in `FSharpInteractive.vsct`. `VsMenu.show` opens one with `IVsUIShell.ShowContextMenu` and passes an `IOleCommandTarget` that knows the items of this one menu. So the menus have the Visual Studio look, icons from the image catalog, access keys, and the keys of the standard commands (Copy, Select All, Find), which the menu of the transcript places with `CommandPlacements`. `VsMenu.attach` opens a menu for a right-click, Shift+F10 and the Menu key. WPF raises `ContextMenuOpening` only for an element with a `ContextMenu`, so `attach` sets an empty one, and the handler stops it. From the keyboard, `VsMenu.attachAt` opens the menu at a point that the element gives: the end of the selection in the transcript, the ⋯ button of a cell, or the row of a value.

The keyboard can get to the buttons of a cell and to the rows of the Values panel. The buttons of a cell are invisible (opacity 0, not hidden) until the pointer or the keyboard focus is on the cell, because a hidden button cannot take the focus. WPF's Tab does not go into the buttons of a `FlowDocument`. Also, the window uses the editor key bindings, so Tab, Shift+Tab and Esc come as editor commands (`VSStd2K` TAB, BACKTAB and CANCEL). Without a handler, Visual Studio gives them to the input box. `InteractiveToolWindow` handles them while the transcript has the focus: Tab goes through the buttons of the cells (`InteractiveControl.TranscriptKey`), and Esc on a button goes back to the transcript. Enter and Esc in the find box and in the box for the program's input also come as editor commands, and the window gives them to that box. Typing in the transcript goes to the input box, but typing in a text box of a cell stays in that box. A row of the Values panel is a focusable panel with an automation peer (a tree item with the name of the value), so UI Automation and screen readers see it.

## Debugging

### Problems of the built-in F# Interactive

- It started the attach and did not wait for it to complete. Code sent at once missed its breakpoints.
- `#dbgbreak` stops in generated code, not in the script.
- For a file with unsaved changes, the checksum in the debug information did not agree with the file on disk. The debugger did not trust the symbols.
- The debugger selected the debug engine automatically. It did not always select the correct engine.

### What Debug in F# Interactive does

`Commands.debug` does these steps:

1. It saves the file, so that the file on disk agrees with the debug information.
2. It makes sure that the session runs with `--debug+ --optimize-` (`attachDebugger`). If the session runs optimized code, it does a Reset with debugging (`SessionManager.Reset(true)`). The values of the session are lost. When `Echo.debugResetQuestion` has a question (much work to lose), `Controls.confirmDebugReset` asks first. If the user says No, `attachDebugger` returns `ResetDeclined`, and the command stops.
3. It attaches the CoreCLR engine `{2E36F1D4-B23C-435D-AB41-18E608940038}` with `Process2.Attach2`.
4. It waits until `Debugger.DebuggedProcesses` contains the host process, for a maximum of 10 s.
5. It adds a temporary breakpoint on the first code line of the sent code. It does this only when no enabled breakpoint is already in the sent lines. The breakpoint must exist before the code is sent, because the debugger binds breakpoints when the module of the submission loads.
6. It sends the code. The window does not use `#dbgbreak` (`debugBreak = false`).
7. It removes the temporary breakpoint when the cell finishes.

The debugger stays attached after the cell. Then breakpoints in the script also stop code that is sent later with Alt+Enter. The **Debug** toolbar button attaches and detaches the debugger. The setting `scriptDebugging` (default on) starts each session with `--debug+ --optimize-`.

### The moved binding problem

Each submission is its own in-memory module. The PDB document of the module is the script. A breakpoint on a line that has no code in a module binds to the next line with code in that module.

Example: you send `let fib n = ...`, then later you send `fib 20`. A breakpoint inside `fib` binds correctly in the first module. It also binds to the `fib 20` line in the second module. Thus the debugger also stops on `fib 20`, which is incorrect.

`skipMovedBinding` in `Commands.fs` handles `OnEnterBreakMode`. It examines the last breakpoint hit in the session process. If the bound location is not on the line of its breakpoint, and the same breakpoint also has a location on its own line, it disables the moved location and continues. A breakpoint on a line with no code anywhere keeps the usual behavior.

## Settings and logs

The settings use Unified Settings. `registration.json` declares them in the category `languages.fsharp.modernInteractive` (Tools > Options > Languages > F# > F# Interactive (Modern)). `Settings.fs` reads them and follows changes.

| Setting | Default |
| --- | --- |
| `replaceBuiltIn` | true |
| `sendWithoutSelection` | `block` (or `line`) |
| `moveCaretAfterSend` | true |
| `inlineResults` | true |
| `enterRuns` | false |
| `showTimings` | true |
| `scriptDebugging` | true (applies to the next session) |
| `startupScript` | empty (`--use`) |
| `sessionArguments` | empty (applies to the next session) |
| `maxOutputLines` | 5000 |
| `keepTranscript` | true |
| `fastReset` | true |
| `confirmReset` | true |
| `scriptCells` | true |
| `scriptCellKeys` | true |

Logs:

- `%LOCALAPPDATA%\FSharpInteractive\vsix.log`: the package. It records the host command line, state changes (not the change from Ready to Busy and back that each cell makes), settings, attach and breakpoint events, and exceptions. The file starts again when it is larger than 2 MB.
- `%LOCALAPPDATA%\FSharpInteractive\host.log`: the host. The environment variable `FSHARP_INTERACTIVE_LOG` can set a different path. All host processes write to the file. The file starts again when it is larger than 1 MB.

## Testing

- `tests\FSharp.Interactive.Host.Tests`: xUnit tests of the host. `SessionTests.fs` and `ValuesTests.fs` use a session in the test process (`Harness.fs`). `ServerTests.fs` starts the host process and uses the pipe.
- `eng\Deploy-Experimental.ps1`: builds the VSIX and installs it into the Exp instance of VS 2026 or later. Close the Exp instance before you run it.
- `eng\Probe-Interactive.ps1`: drives the window in the Exp instance through DTE and saves screenshots to `artifacts\screenshots`. Run it with Windows PowerShell 5.1. The `-Steps` parameter lists the actions, for example `window,idle,send:2,shot:first`. Steps include `debug:A-B`, `bp:N`, `break`, `go` and `bpinfo` for debugging tests. The default script is `tests\Scripts\Demo.fsx`.
  - Some steps use no DTE, so they work while a modal dialog is open: `rclick:NAME` and `mclick:NAME` (the real mouse on an element), `hover:TEXT`, `menu` (prints the items of the open menu and their access keys), `dialog:BUTTON` (also a Win32 dialog of VS, for example "Inconsistent Line Endings"), `names:TEXT` (the type and name of each control whose name contains TEXT), `focused` (the control that has the keyboard focus), `clipboard` and `setting:NAME=VALUE`.
  - `expect:TEXT` checks the output of the step before it. When a check fails, the probe exits with 1.
  - The mouse steps know swapped mouse buttons. The probe puts the VS window in the work area, so a taskbar on the left does not cover it.
  - Visual Studio does not always see a change of its settings file while it runs. So `setting:` steps at the start apply before the probe starts VS.
- `eng\Smoke-Test.ps1`: runs the main scenarios with the probe and 40 checks: send code, the menus and their access keys, a picture, the Reset question, the link that runs the cells again, Notebook mode, and the question before the debugger resets the session. It restarts the Exp instance with "Compile for debugging" off, and it puts the settings file back at the end. It uses the real mouse and keyboard for about three minutes. `-Deploy` deploys first.

```powershell
dotnet test tests\FSharp.Interactive.Host.Tests
powershell -File eng\Deploy-Experimental.ps1
powershell -File eng\Probe-Interactive.ps1 -Steps window,idle,send:2,send:6,idle,shot:first
powershell -File eng\Smoke-Test.ps1 -Deploy
```

## Notebook mode

`SessionManager.Notebook` is a mode of the transcript, saved with it (`SavedTranscript.notebook`). In notebook mode:

- `RunInPlace` makes a new `Cell` with the next run number and puts it in the place of the old one (`CellReplaced`). The window swaps only that cell's view. Values that FSI already made stay: a run shadows the old bindings, it does not remove them.
- `RunToHere` runs the finished cells from the first to the given one, in place and in order, as one batch (`Cell.Batch`). When a cell of the batch fails, `finish` in `SessionCells` cancels the cells of the batch that wait in the queue ("Not run: a cell above failed."). When the user stops a cell of the batch (`Cell.InterruptRequested`), the cells that wait do not run either ("Not run: the run was stopped."), also when the cell ended before the Stop. Run All Cells, Run all again and the link after a Reset use a batch too. With `restart`, it resets the session first.
- `Delete` and `Move` change the list of cells (`CellRemoved`, `CellMoved`).
- A cell is stale when a cell above it ran after it (`Notebook.stale`): the run numbers of the cells that ran, top to bottom, are not in order. This needs no extra state, and it also works after a move.
- Edit in the window keeps the cell in `editing`; the next submit of the input box runs in place of that cell. When the code changed, the cell loses its link to the source lines.

The input box closes the completion list when a character that cannot be in a name is typed. Before, the list stayed open over the rest of the line, and Enter put its item in place of all of it.

## The window and the debug layout

Visual Studio has one window layout for design and one for debugging. A tool window that is open in one layout is not always in the other, so the window went away when debugging started. `InteractiveToolWindow` gets the frame notices (`IVsWindowFrameNotify3`, through `VSFPROPID_ViewHelper`). A close by the user sends `FRAMESHOW_BeforeWinHidden` and `FRAMESHOW_Hidden`; a change of the layout sends neither. When the debugging UI context changes and the user has the window open, the window shows again (`ShowNoActivate`). In each layout, the window is where the user put it last in that layout.

## Cells in scripts

`Logic/ScriptCells.fs` finds the cells of a script: a line that starts with `// %%` starts a cell (the percent format of Jupytext). The code before the first marker is a cell when it has code. A cell without code (only comments) does not run.

`Editor/CellBar.fs` puts a bar after each marker line, in an adornment layer. The bar keeps a record of each run: a tracking span of the lines that ran, the session cell, the code, and the session generation when it finished. The record of a cell is the record with the highest run number whose span starts in the cell now, so the records follow edits. From the records the bar shows:

- stale: `Notebook.stale` over the run numbers of the cells (in this session only).
- edited: the code of the cell is not the code of the run.
- earlier session: the run finished in an earlier generation of the session.

A run counts for a cell only when it is all the code of the cell, also for Alt+Enter on a selection.

Ctrl+Enter (`OPENLINEABOVE`) and Shift+Enter (`RETURN` with Shift) come to the priority command target. It takes them only in an `.fsx` file with cells and with no completion list open, so the keys keep their usual meaning elsewhere.

The package sets `SessionManager.Instance` after Visual Studio can restore editors, so the bar does not keep the session. The package sends the session events to the bars (`CellBar.NotifyReplaced`, `CellBar.NotifySessionChanged`). In notebook mode, a cell runs in the place of its last run (`SessionManager.RunInPlace`). When the window runs a cell again in its place, the record moves to the new cell, except when the run came from the bar, which has its own record.

`finish` in the session calls the handlers of a finished cell in `try`/`with`. A handler that throws must not stop the session, because the session would stay busy.

## The web site

`mkdocs.yml` builds the site from `docs/` with MkDocs Material. `.github/workflows/pages.yml` builds it with `--strict` (a broken link stops the build) and publishes it on GitHub Pages. To try it: `pip install mkdocs-material`, then `mkdocs serve`.

## More than one session

Each session is a `SessionManager` with an id. The `Sessions` module (end of `Session.fs`) keeps the list, the active session, and the session of each script. Session 0 always exists.

Each session has its own window: an instance of `InteractiveToolWindow` (`MultiInstances = true`) with the id of the session as its instance number. Visual Studio docks, tabs and floats the windows. The window knows its instance number only when its frame exists, so it makes its control in `OnToolWindowCreated`. It has a `Border` as its content from the start, because the frame needs content when Visual Studio makes it.

Visual Studio does not restore tool windows with more than one instance. When Visual Studio asks to close (`QueryClose`), the package writes the ids of the open windows to `windows.txt` in the data folder, and it opens them again after the next start. During the close, `ToolWindowIds.shuttingDown` is true, so the windows that close do not end their sessions.

When the user closes a window (`FRAMESHOW_DestroyMultInst`), its session ends and its transcript file goes. The first window is different: its session stays, and a new window shows it again.

The active session is the session of the window that had the keyboard focus last. A tab that comes to the front does not change it, because the window of a session comes to the front when code runs in it.

Code from a script goes to `Sessions.forScript`: the session where the script ran first, else the active session. Each transcript file (`transcript.json` for session 0, `transcript-N.json` for the others) keeps the name, the options and the scripts of its session.

`TranscriptStore` saves 1.5 seconds after a change, on another thread. Each snapshot has a number, and a file gets only a snapshot that is newer than the one it has. After `Forget`, no save writes the file again. Without a solution or a folder, the files are in the data folder, and all Visual Studio processes of the instance use them. So each process writes its own temporary file (`transcript.json.<process id>.tmp`) before it replaces the file. The last process that saves wins.

`Transcript.fileForSession` gives the file of a session:
- With a solution: `<solution folder>\.vs\<solution name>\FSharpInteractive\`.
- In Open Folder mode (`VSPROPID_IsInOpenFolderMode`): `<folder>\.vs\FSharpInteractive\`. In this mode, `GetSolutionInfo` gives the folder as the solution file, so the package must check the mode first. The folder events (`OnAfterOpenFolder`, `OnBeforeCloseFolder`, `OnAfterCloseFolder`) save and load the transcripts as the solution events do.
- Else: the data folder.

The windows show no transcript while a solution or a folder opens (`beginOpen` in `Package.fs`). Without this, the transcript of the old place (often the one without a solution, with its errors) showed until the solution was open. The wait starts:
- When the package starts and `VSPROPID_IsSolutionOpening` is true. Visual Studio that starts with a solution or a folder makes the package and the restored windows before the solution is open, and `GetSolutionInfo` gives no file and no folder then.
- At `OnBeforeOpenSolution`. A large solution can take many seconds to load.
- At each close of a solution or a folder. A switch to another solution or folder closes the old one first, and `VSPROPID_IsSolutionOpening` is still false at the close. Open Folder has no event before the open.

During the wait, `TranscriptStore.UnloadAll` saves the transcripts and removes their finished cells from the windows. The first load of a new transcript and the start of a new window's session wait (`Sessions.whenOpen`). The open event loads the transcripts of the new place (`TranscriptStore.SolutionChanged`) and then calls `Sessions.opened`, which runs the actions that wait. Cells that ran during the wait stay after the restored cells, and go to the file of the new place. An open that stops, and a close without an open, give no event: a timer of 0.5 seconds loads the transcripts of the current place when `VSPROPID_IsSolutionOpening` is false at two ticks. The log tells "waiting for the solution or folder to open", "solution closed" and "solution changed".

After each open and close of a solution or a folder, each session goes to the new folder (`SessionManager.FollowSolution`) and keeps its process and its values. The window shows the new folder at once. The process changes its folder with the next code from the input box (`pendingDirectory`, as after a spare that started in another folder). Code from a script goes to the script's folder in any case. The host changes its folder only before a submission, so code that runs during the change keeps its folder. Code from the input box that waits in the queue runs in the new folder. During a start, `pendingDirectory` stays set, so a process that started in the old folder (a spare) goes to the new one. The cell that runs and the cells in the queue stay in the window (`Clear` removes only finished cells), and they go to the transcript of the new solution.

The data folder (`Log.dataFolder`) is `%LOCALAPPDATA%\FSharpInteractive`. It has the transcripts without a solution, `windows.txt`, `history.txt` and the copies of loaded projects. An instance with a root suffix uses a subfolder with the name of the suffix. For example, the experimental instance of the tests uses `FSharpInteractive\Exp`, so the tests do not change the files of the normal instance. The logs stay in `%LOCALAPPDATA%\FSharpInteractive` for all instances.

All the sessions share one spare process (Fast Reset). Only a session without its own options makes it and takes it, because the spare has the default arguments.

The input boxes share the history file. Each box reads the file again before it adds an entry.

The completion and the checks of an input box use the session in the properties of its text buffer (`Connection.SessionKey`).

## Subscriptions and lifetimes

The sessions and their cells live longer than the windows and the editor views. A subscription from a short-lived object to a long-lived source keeps the short-lived object in memory. So each such subscription has an `IDisposable`, and its owner disposes it:

- A cell view in the window (to its cell, its output and its `Origin`): when the cell goes (Clear, delete, a run in place) and when the window closes (`InteractiveControl.Close`).
- An inline result and a cell bar run in an editor: when the result or the run goes, and when the view closes.
- The settings, the session list and the text buffer: when the editor view closes.
- The hover buttons of an output: the scroll handler on the transcript viewer is there only while the buttons show.

A cell bar keeps only the last run of each cell, from a session that still exists.

The host process: the `Process` object goes when the process ends. A host that does not connect in 60 seconds is killed. `Shutdown` ends the running and the queued cells, so that the code that waits for the session (a debugger attach, a temporary breakpoint) sees the end.

In the host, user code that the window starts (Expand, Table, Chart, Variables) runs on its own thread with a time limit of 5 seconds. A lazy sequence that does not end cannot keep a thread busy for good. Console output goes out on one sender thread, so an interrupt never stops a message in the middle. For the same reason, the evaluation thread does not write to the pipe when the program reads `Console.In`.
