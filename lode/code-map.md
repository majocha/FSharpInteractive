# Code map

Where each concern is. Each source file starts with a `///` comment that tells its purpose. Read
that comment before you read the code. [DESIGN.md](../docs/DESIGN.md) tells how the parts work
together.

```mermaid
flowchart LR
  subgraph devenv["devenv (.NET Framework 4.8)"]
    Commands["Commands.fs<br/>editor commands"] --> Session["Session.fs<br/>SessionManager"]
    Window["Ui/*<br/>tool window"] --> Session
    Editor["Editor/*<br/>MEF parts"] --> Session
    Session --> Cells["Logic/SessionCells.fs<br/>queue, batches, numbers"]
    Session --> Conn["HostConnection.fs"]
  end
  Conn <-- "JSON-RPC, named pipe<br/>Shared/Protocol.fs" --> Server
  subgraph host["host process (.NET 10)"]
    Server["Server.fs"] --> HostSession["Session.fs<br/>FsiEvaluationSession"]
    HostSession --> Values["Values.fs"]
    HostSession --> Console["ConsoleCapture.fs"]
  end
```

## src/Shared

- `Protocol.fs`: the messages between the window and the host. Both projects compile this file.

## src/FSharp.Interactive.Host (host process, .NET 10)

| File | Concern |
| --- | --- |
| `Program.fs` | Command line, pipe server start, exit when devenv exits |
| `Server.fs` | The JSON-RPC methods |
| `Session.fs` | `HostSession`: evaluation thread (STA), language service thread, colors thread, interrupt |
| `ConsoleCapture.fs` | `Console.Out`, `Console.Error` and `Console.In` to and from the window |
| `Values.fs` | Value previews, expand rows, tables, the handle registry, "Copy as F#" code |
| `TypeNames.fs`, `TypePatterns.fs` | F# names and active patterns for `System.Type` |
| `Desktop.fs` | WinForms in scripts, message loop between cells |
| `TextBuilding.fs` | `sb.Add`: `StringBuilder` append that returns unit |

`src/FSharp.Compiler.Interactive.Settings` is the unchanged dotnet/fsharp source of the `fsi`
object. The FSharp.Compiler.Service package does not include it. Do not change it.

## src/FSharp.Interactive.Vsix (package in devenv)

| File | Concern |
| --- | --- |
| `Package.fs` | Package start, services, solution and folder events |
| `Commands.fs` | Send code, debug, the priority command target that takes over the built-in commands |
| `Session.fs` | `SessionManager` (the process, the spare, the output buffer, the notices), the `Sessions` module |
| `Logic/SessionCells.fs` | `SessionCells`: the transcript, the queue, batches, run numbers, generation |
| `Logic/Cell.fs` | `Cell`, `CellState`, `Origin` |
| `HostConnection.fs` | Start the host process, JSON-RPC client |
| `Settings.fs`, `registration.json` | Tools > Options settings |
| `TranscriptStore.fs` | Save and load the transcript files |
| `FSharpInteractive.vsct` | Commands, menus and context menus |
| `Logic/*.fs` | Logic without VS or WPF, for example the lexer and the code colors (`Coloring.fs`). The Logic tests compile these files |
| `Editor/*.fs` | MEF parts for editors: input box content type, completion, signature help, inline results, cell bars, source links that follow edits (`SourceLinks.fs`) |
| `Ui/ToolWindow.fs` | The tool window pane: command routing for the window ([keyboard-routing.md](window/keyboard-routing.md)) |
| `Ui/InteractiveControl.fs` | The window content: toolbar, transcript viewer, Values panel, input box, find bar |
| `Ui/CellView.fs` | One cell in the transcript, including the box for the program's input |
| `Ui/InputEditor.fs` | The input box (a VS text view) and its REPL keys |
| `Ui/ValueTree.fs`, `Ui/Chart.fs` | Values panel tree, charts |
| `Ui/VsMenu.fs` | Context menus from the `.vsct` file |
| `Ui/Controls.fs`, `Ui/Palette.fs` | XAML styles parsed at run time, theme colors and fonts |
| `Ui/TranscriptFind.fs` | Find in the transcript |

## tests

- `tests/FSharp.Interactive.Host.Tests`: xUnit tests of the host, in process and over the pipe.
- `tests/FSharp.Interactive.Logic.Tests`: xUnit tests of `Logic/*.fs`.
- `tests/Scripts`: scripts for manual checks in the Exp instance. `Demo.fsx` is the demo.
- `tests/Projects`: sample projects for "Load into F# Interactive".
