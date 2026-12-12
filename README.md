# F# Interactive (Modern)

A new F# Interactive window for Visual Studio 2026 and later. It is a separate VSIX. It replaces the
built-in F# Interactive and runs scripts on .NET (not .NET Framework).

## Features

- A transcript of cells: colored code, the file and lines that each cell comes from, the time,
  the console output (ANSI colors), errors with links to the code, and exceptions with their stack trace.
- Values that you can open: lists, records and objects expand in place. Collections of records
  show as a table.
- An input box that is a real editor: F# colors, completion, Quick Info, smart indent and history (Up and Down).
  Enter runs the input when it is complete. Shift+Enter adds a line.
- Results in the editor: after Alt+Enter in an `.fsx` file, the result shows at the end of the code.
- Alt+Enter without a selection sends the declaration at the caret and moves to the next one.
- Debugging that works:
  - **Debug in F# Interactive** saves the file, attaches the debugger, waits until it is attached,
    and stops on the first line of the sent code (or on your breakpoints in that code).
  - When the debugger is attached (the **Debug** button), breakpoints in your script stop the code that you send.
  - Each submission is a separate module, so VS can bind a breakpoint to a wrong line in a later submission.
    The extension skips these locations.
- The old commands go to this window: Alt+Enter, Alt+', Ctrl+Alt+F, Debug In Interactive, Reset, Stop.
  A setting turns this off.
- `FSharpInteractive.Evaluate <code>` in the Command Window (`alias fsi FSharpInteractive.Evaluate`).
- Settings in Tools > Options > Languages > F# > F# Interactive (Modern).

## How it works

- `src/FSharp.Interactive.Host`: a .NET process that hosts `FsiEvaluationSession` from FSharp.Compiler.Service.
  It talks JSON-RPC (StreamJsonRpc) on a named pipe. Interrupt uses `ControlledExecution`.
- `src/FSharp.Interactive.Vsix`: the VS package (net48). The window is WPF; the input box is a VS editor view.
- `src/Shared/Protocol.fs`: the messages between the two.

## Build and try

```powershell
dotnet test tests\FSharp.Interactive.Host.Tests
powershell -File eng\Deploy-Experimental.ps1
```

`eng\Probe-Interactive.ps1` drives the window in the Exp instance through DTE and saves screenshots
(`-Steps window,idle,send:2,shot:first`; the script lists the steps).

## Status

Work in progress. Checked in the Exp instance of VS 2026: the window, sending code, inline results, errors,
Debug in F# Interactive, and breakpoints hit by code that you send. Not checked yet: typing in the input box
(completion, Quick Info, history), the Values panel, tables, reading console input, Stop and Reset,
Run Script, and the light theme. The icon is a placeholder.
