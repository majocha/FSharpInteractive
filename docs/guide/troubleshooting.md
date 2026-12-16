# Problems and logs

## Logs

| Log | Path |
| --- | --- |
| The window | `%LOCALAPPDATA%\FSharpInteractive\vsix.log` |
| The session process | `%LOCALAPPDATA%\FSharpInteractive\host.log` |

To open the log of the window, click **⋯** > **Open the log** on the toolbar. The environment variable
`FSHARP_INTERACTIVE_LOG` changes the path of the session log.

When you report a problem, add the lines of the logs from the time of the problem.

## Known problems

- When the debugger stops in code that F# Interactive compiled, the Locals window can be empty. This is a
  problem in F# Interactive, not in this extension.
- The PerfTip of Visual Studio (for example "≤ 1 ms elapsed") can show on top of a result at the end of a line.
- WPF does not work in the session yet. WinForms works.

## Questions

**The window does not open with Ctrl+Alt+F.**
Make sure that "Replace the built-in F# Interactive" is on. You can also click View > Other Windows >
**F# Interactive (Modern)**.

**Ctrl+Enter does not run a cell.**
The file must be an `.fsx` file with a `// %%` line, and no completion list can be open. Make sure that
"Cells in scripts" and "Ctrl+Enter and Shift+Enter run cells" are on.

**"F# Interactive did not start. The .NET Desktop Runtime 10.0 (x64) is not installed."**
The session needs this runtime. Click **Download** on the message, install the runtime, and run the code
again. The details under the message show the runtimes that are installed.

**A breakpoint does not stop the code.**
Click **Debug** on the toolbar to attach the debugger. Make sure that "Compile for debugging" is on. If you
changed the setting, click Reset.

**Values are gone after Visual Studio starts again.**
The transcript comes back, but the values do not. Click **Run all again** under the restored cells.

**The session uses too much memory.**
Turn off "Fast Reset". Then no spare session process waits in the background.
