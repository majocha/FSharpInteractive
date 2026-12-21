# F# Interactive (Modern)

[![Visual Studio Marketplace](https://vsmarketplacebadges.dev/version-short/majocha.FSharpInteractiveModern.svg)](https://marketplace.visualstudio.com/items?itemName=majocha.FSharpInteractiveModern)
[![User guide](https://img.shields.io/badge/docs-user%20guide-6a1b9a)](https://majocha.github.io/FSharpInteractive/)

A new F# Interactive window for Visual Studio 2026 and later. It is a separate VSIX. It replaces the
built-in F# Interactive and runs scripts on .NET (not .NET Framework).

**The user guide: [majocha.github.io/FSharpInteractive](https://majocha.github.io/FSharpInteractive/)**
(also in [docs/guide](docs/guide/README.md)).

![The F# Interactive window with cells, a table and the Values panel](docs/images/window.png)

## Install

- **Releases:** install [F# Interactive (Modern) from the Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=majocha.FSharpInteractiveModern),
  or in Visual Studio from Extensions > Manage Extensions (search for "F# Interactive (Modern)").
  Visual Studio updates it when a new release comes out.
- **The latest build:** get it from the [Open VSIX Gallery](https://www.vsixgallery.com/extension/FSharp.Interactive.Modern.8c4e2a71-5f3b-4d9e-a6c0-1b2d3e4f5a60).

Each push to `main` publishes a new build on the Open VSIX Gallery. From version 0.1.20, the extension adds this gallery's feed
to Visual Studio, and Visual Studio finds the updates (Extensions > Manage Extensions > Updates). For an
earlier version, install the latest build once by hand, or add
`https://www.vsixgallery.com/feed/extension/FSharp.Interactive.Modern.8c4e2a71-5f3b-4d9e-a6c0-1b2d3e4f5a60`
in Tools > Options > Environment > Extensions > Additional Extension Galleries.

Releases go to the [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=majocha.FSharpInteractiveModern) and to
[GitHub releases](https://github.com/majocha/FSharpInteractive/releases). The Marketplace build does not add the
gallery feed: it gets only releases. To make a release, run the Release workflow in the Actions tab. It publishes with
Marketplace Trusted Publishing, so no token is kept in the repository. The top of
[release.yml](.github/workflows/release.yml) tells the Marketplace setup.

You need Visual Studio 2026 with F# language support, and the .NET SDK 10 or later. The session needs the
.NET Runtime and the .NET Desktop Runtime, and the .NET SDK for Windows contains the two runtimes. If a runtime
is missing, the window tells which one and gives a download link.

## Features

- A transcript of cells: code with the colors of the editor, also for functions, types and modules, the file and lines that each cell comes from, the time,
  the console output (ANSI colors, `\r` progress lines, and clear screen `ESC[2J`), errors with links to the
  code, and exceptions with their stack trace. Below an exception, each line of your files in the stack trace
  is a link. The link to the file and lines follows your edits while the file is open.
  Point at the console output to get two buttons: copy it, or open it in an editor. A long output shows its
  last lines, as a terminal does. When code returns nothing, the dimmed `val it: unit = ()` shows that it
  finished.
- Console input: when code reads from the console (`Console.ReadLine()`), the cell shows a field for the
  text. Code from the input box gives the field the keyboard focus; code from an editor leaves the focus in
  the editor.
- Values that you can open: lists, records and objects expand in place. Collections of records
  show as a table. A byte array shows as a hex table (offset, bytes, text). **Copy as F#** copies a `let`
  binding that makes the value again, with all of its items, and **Copy all as F#** in the Values panel
  copies all the values of the session.
- Pictures: a value that is a `System.Drawing.Image` (WinForms, ScottPlot and others) or the bytes of a PNG,
  JPEG, GIF or BMP file shows as a picture under its cell. Right-click it to copy it or save it. The saved
  transcript keeps pictures up to 2 MB.
- Charts: a collection of numbers, of (x, y) pairs, or a map from numbers to numbers has a **chart**
  chip. It draws a line (or dots for pairs that are not in x order). Point at it to see each value.
- **Load into F# Interactive** on a project in Solution Explorer: it builds the project and sends a cell
  with `#r "nuget: ..."` for the packages and `#r` for a copy of the build output. The projects that it
  references come too, each one after the projects it needs, with their packages. Because the session uses a
  copy, the project can build again. When a loaded project builds again, the window says so; load it again
  to get the new build (this resets the session). If an assembly needs a newer FSharp.Core than the
  session has, the window warns you. In the Command Window: `FSharpInteractive.LoadProject <name>`.

  ![A loaded project and a chart of a list of numbers](docs/images/chart.png)
- The transcript stays when you close Visual Studio. It is saved in the `.vs` folder of the solution or of
  the folder that you opened (without them, in `%LOCALAPPDATA%\FSharpInteractive`), and it shows again when
  the solution opens:
  code, output, results, errors, the links to the source, and the tables and charts that you opened.
  A live value cannot go to a new process, so **Run all again** runs the cells that succeeded again,
  in order, to make the values again. A cell keeps its link to the source when the file still has its code.
  You can turn this off in the options ("Keep the transcript").
- Cells in scripts: a `// %%` line in an `.fsx` file starts a cell (the percent format of Jupytext and
  VS Code). Ctrl+Enter runs the cell at the caret, and Shift+Enter runs it and goes to the next cell.
  A bar on each `// %%` line has **Run**, **Run to here** and **Debug**, and the state of the last run:
  the run number, the time, and the marks **stale** (a cell above ran after it), **edited** (the code
  changed after the run) and **earlier session** (a reset after the run).
  See [Cells in scripts](https://majocha.github.io/FSharpInteractive/guide/script-cells/).

  ![Cells in a script, with run numbers and stale marks](docs/images/script-cells.png)
- More than one session: **New session** on the toolbar opens another session, with its own process,
  transcript and options, in its own window. Visual Studio docks the windows as tabs, side by side, or on
  another monitor. A script stays with the session where it ran first; right-click > **F# Interactive
  Session** moves it. The windows, names, options and transcripts come back when Visual Studio starts.
  See [More than one session](https://majocha.github.io/FSharpInteractive/guide/multiple-sessions/).
- Notebook mode (the **Notebook** button): a cell runs again in its place, not as a new cell at the end, and
  its number changes to the new run number. **Edit** puts a cell's code in the input box with a banner; run it,
  and the cell changes in its place (Esc cancels). The **⋯** menu of a cell has **Run to here** (the cells from
  the first to this one, in place and in order), **Restart and run to here** (the same in a new session),
  **Move up**, **Move down** and **Delete**. A run stops at the first cell that fails, or at Stop. A cell gets
  a **stale** mark when a cell above it ran after it, because its values can be out of date. The mode is kept
  with the transcript.
- Find in the transcript: Ctrl+F (also from the input box) opens a find bar. All matches get a highlight,
  and the bar shows "3 of 12". Enter or F3 goes to the next match, Shift+Enter or Shift+F3 to the previous
  one, and Esc closes the bar. Text that you selected in the transcript is the first query.
- Drop files on the window: an `.fsx` or `.fs` file gives `#load`, a `.dll` gives `#r`, a project is
  loaded into F# Interactive, and another file gives its path as a string. The text goes in the input box,
  so you can change it before you run it. Files from Solution Explorer work too.
- An input box that is a real editor: F# colors, completion, Quick Info, smart indent and history (Up and Down).
  The colors of names (functions, types, modules) come from the session, so they know the code that ran before.
  Signature help shows the parameters of a method (with its overloads) or of an F# function while you type its arguments.
  As in notebooks, Enter adds a line and Shift+Enter runs the input. Enter after a final `;;` also runs it.
  Ctrl+Enter always runs. To have Enter run complete input and Shift+Enter add a line (as in the F#
  Interactive console), set "Enter runs complete input" in Tools > Options > F# Interactive. The box grows with the code up to half
  of the window. Drag its top edge to make it taller (it stays that tall); double-click the edge to size it
  to the code again.
- Errors before you run: the session checks the input as you type, with the values and types that it has
  now. Errors and warnings get squiggles (point at one to read it), and the line below the input names the
  first one. While the input is unfinished, there are no squiggles.

  ![Squiggles in the input box for a type error and a name that is not defined](docs/images/errors.png)
- Results in the editor: after Alt+Enter in an `.fsx` file, the result shows at the end of the code. Click
  it to go to its cell in the window. When you run the cell again from the window, the result shows the new
  run. After a reset, the result is dimmed and marked **earlier session**. Code that a Stop or a Reset ended
  shows **stopped**, and code that did not start shows **not run**.

  ![Results at the end of the code in the editor](docs/images/editor.png)

- Alt+Enter without a selection sends the declaration at the caret and moves to the next one.
- Pipelines one step at a time: code that starts with `|>` continues the last result (`it |> List.map f`).
  Send the first line, then each `|>` line with Alt+'. This works in the input box too.
- Debugging that works:
  - **Debug in F# Interactive** saves the file, attaches the debugger, waits until it is attached,
    and stops on the first line of the sent code (or on your breakpoints in that code).
  - When the debugger is attached (the **Debug** button), breakpoints in your script stop the code that you send.
  - Each submission is a separate module, so VS can bind a breakpoint to a wrong line in a later submission.
    The extension skips these locations.

  ![The debugger stopped in a script function that the window called](docs/images/debug.png)

- The old commands go to this window. Alt+Enter, Alt+' and Debug In Interactive go here from F# editors.
  Ctrl+Alt+F, Stop and Reset go here from anywhere. A setting turns this off.
- Reset is fast: a spare session process starts in the background and waits, so Reset takes less than
  0.1 s. The option "Fast Reset" turns this off (the spare uses memory). When the session has much work
  (10 or more cells, or 30 s of run time), Reset asks first. After a Reset, the link **Run the 3 cells again (1.2 s)**
  makes the values again.
- WinForms works: the session references it, and a window that a cell shows stays open and answers
  between cells. WPF does not work yet (a compiler limit); the window says so.
- When `#r "nuget:"` fails because a feed needs a sign-in, the cell says how to sign in.
- `#i "nuget: ./packages"` with a relative folder works: the folder is found from the script's folder.
- Paket works through `--compilertool`. A `#r` of a dependency manager that the session does not have gets a
  hint with the steps.
- The F# language of your solution: when the `global.json` of the folder selects an older .NET SDK, the
  session uses the F# version of that SDK (`--langversion`). Code that runs in F# Interactive then also
  builds. The start notice shows it, for example "F# 10.0 of SDK 10.0.405".
- `#clear` clears the transcript, and `#quit` ends the session (the next code starts a new one).
- Save the session (the **⋯** menu) as an `.fsx` script (the code that ran without errors) or as an `.ipynb`
  notebook for Polyglot Notebooks or Jupyter (each cell with its output, result and error). **Clear** asks
  first when the transcript has cells that are not saved.
- `#help` text shows as plain text, and timing lines (`#time`) are dimmed.
- `FSharpInteractive.Evaluate <code>` in the Command Window (`alias fsi FSharpInteractive.Evaluate`).
- Keyboard access: Tab goes through the buttons of the cells, and Esc goes back to the transcript. The rows
  of the Values panel take the focus (Up, Down, Enter). Shift+F10 or the Menu key opens the menu of the
  transcript, a cell or a value. Buttons and rows have accessible names for screen readers.
- Settings in Tools > Options > Languages > F# > F# Interactive (Modern).

Ideas from the F# Interactive issues in dotnet/fsharp: [docs/ISSUES.md](docs/ISSUES.md).

## How it works

- `src/FSharp.Interactive.Host`: a .NET process that hosts `FsiEvaluationSession` from FSharp.Compiler.Service.
  It talks JSON-RPC (StreamJsonRpc) on a named pipe. Interrupt uses `ControlledExecution`.
- `src/FSharp.Interactive.Vsix`: the VS package (net48). The window is WPF; the input box is a VS editor view.
- `src/Shared/Protocol.fs`: the messages between the two.
- Design: docs/DESIGN.md

## Logs

- The window writes `%LOCALAPPDATA%\FSharpInteractive\vsix.log`.
- The host writes `%LOCALAPPDATA%\FSharpInteractive\host.log`. The `FSHARP_INTERACTIVE_LOG`
  environment variable changes the path of the host log.

## Build and try

```powershell
dotnet test tests\FSharp.Interactive.Host.Tests
dotnet test tests\FSharp.Interactive.Logic.Tests
powershell -File eng\Deploy-Experimental.ps1
```

`eng\Probe-Interactive.ps1` drives the window in the Exp instance through DTE and saves screenshots
(`-Steps window,idle,send:2,shot:first`; the script lists the steps). `eng\Smoke-Test.ps1 -Deploy`
deploys the extension and checks the main scenarios. It uses the mouse and keyboard for about three
minutes.

## Status

Work in progress. Checked in the Exp instance of VS 2026: the window, sending code, inline results, errors,
Debug in F# Interactive, breakpoints hit by code that you send, completion and its descriptions,
Quick Info, history (Up), `FSharpInteractive.Evaluate`, the Values panel, tables, Stop, Reset,
Run Script, reading console input, charts, Load into F# Interactive, the saved transcript and
Run all again, and the dark and light themes.

## Known problems

- When the debugger stops in code that F# Interactive compiled, the Locals window is empty and
  the debugger cannot evaluate the local values. This is a problem in F# Interactive, not in this extension.
- The VS PerfTip ("≤ 1 ms elapsed") can show on top of a result at the end of a line.
