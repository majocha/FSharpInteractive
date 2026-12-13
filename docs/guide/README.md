# F# Interactive (Modern): user guide

F# Interactive (Modern) is an F# Interactive window for Visual Studio 2026 and later. It runs F# code
and scripts on .NET in a separate process, and it shows the results in a transcript of cells.

## Pages

| Page | Contents |
| --- | --- |
| [Getting started](getting-started.md) | Install, open the window, run your first code. |
| [The window](window.md) | The transcript, output, values, tables, pictures, charts, find, and how to save a session. |
| [The input box](input-box.md) | Keys, history, completion, errors before you run, and the size of the box. |
| [Code from the editor](sending-code.md) | Alt+Enter, Alt+', Run Script, results in the editor, and pipelines. |
| [Cells in scripts](script-cells.md) | `// %%` cells in `.fsx` files: run a cell, run to here, and stale marks. |
| [Notebook mode](notebook-mode.md) | Run cells again in their place, edit, move, and delete cells. |
| [Debugging](debugging.md) | Breakpoints in scripts, Debug in F# Interactive, and Debug Cell. |
| [Projects and packages](projects-and-packages.md) | Load a project, NuGet packages, and package feeds. |
| [Sessions](sessions.md) | Stop, Reset, the startup script, session options, console input, and WinForms. |
| [More than one session](multiple-sessions.md) | New sessions in their own windows, which session runs a script, names, options, and close. |
| [Settings](settings.md) | All the settings in Tools > Options. |
| [Keys](keyboard.md) | All the keys in one table. |
| [Problems and logs](troubleshooting.md) | Known problems and where the logs are. |

## Terms

This guide uses these terms:

| Term | Meaning |
| --- | --- |
| Session | The process that runs your code and keeps its values. |
| Cell | One run of code in the window: the code, its output, and its result. |
| Transcript | All the cells of the window, top to bottom. |
| Input box | The editor at the bottom of the window, where you type code. |
| Script cell | A part of an `.fsx` file that starts with a `// %%` line. |
| Run number | The number in brackets before a cell, for example `[12]`. Each run gets the next number. |
