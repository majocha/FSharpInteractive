# F# Interactive (Modern)

A new F# Interactive window for Visual Studio 2026 and later. It replaces the built-in F# Interactive,
and it runs F# code and scripts on .NET.

[Install from the Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=majocha.FSharpInteractiveModern){ .md-button .md-button--primary }
[Read the guide](guide/getting-started.md){ .md-button }

![The F# Interactive window with cells, a table and the Values panel](images/window.png)

## What it does

| | |
| --- | --- |
| **A transcript of cells** | Each run shows its code, console output, values, errors and time. Values open in place, and collections of records show as tables. [The window](guide/window.md) |
| **Cells in scripts** | `// %%` lines split an `.fsx` file into cells. Ctrl+Enter runs a cell, and stale marks show cells with old values. [Cells in scripts](guide/script-cells.md) |
| **More than one session** | Each session has its own process, transcript and options, in its own window. Dock them as tabs, side by side, or on another monitor. [More than one session](guide/multiple-sessions.md) |
| **Notebook mode** | Cells run again in their place. Run to here, edit, move and delete cells. [Notebook mode](guide/notebook-mode.md) |
| **Results in the editor** | After Alt+Enter, the result shows at the end of the code. Click it to go to its cell. [Code from the editor](guide/sending-code.md) |
| **Debugging that works** | Breakpoints in scripts stop the code that you run. Debug In Interactive stops on the first line. [Debugging](guide/debugging.md) |
| **Errors before you run** | The input box checks the code as you type, with the values of the session. [The input box](guide/input-box.md) |
| **Your projects** | Load a project with its packages and references into the session. [Projects and packages](guide/projects-and-packages.md) |
| **Pictures and charts** | Images show under their cell. Collections of numbers have a chart. [The window](guide/window.md#pictures) |
| **A transcript that stays** | The transcript comes back when the solution opens. Run all again makes the values again. [The window](guide/window.md#the-transcript-after-a-restart) |

![Cells in a script, with run numbers and stale marks](images/script-cells.png)

## Requirements

- Visual Studio 2026 or later, with F# language support.
- The .NET 10 runtime or later.

## Source and problems

The source is on [GitHub](https://github.com/majocha/FSharpInteractive). Report problems in the
[issues](https://github.com/majocha/FSharpInteractive/issues).
