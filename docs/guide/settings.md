# Settings

To open the settings, click Tools > Options > Languages > F# > F# Interactive (Modern). You can also click
**⋯** > **Settings…** on the toolbar of the window.

| Setting | Default | Effect |
| --- | --- | --- |
| Replace the built-in F# Interactive | On | Alt+Enter, Alt+', Ctrl+Alt+F, Debug In Interactive and the Execute In Interactive menu items use this window. When off, they use the built-in F# Interactive, and the editor menu has items for this window. |
| Without a selection, Alt+Enter sends | The declaration at the caret | The declaration is the top-level block around the caret: a `let`, a `type`, or an expression, with its attributes and comments. The other value is "The line at the caret". |
| Move the caret to the next code after sending without a selection | On | Press Alt+Enter again to run the next declaration. |
| Show results in the editor | On | After a run from an F# file, the result or the error shows at the end of the code. |
| Enter runs complete input | Off | Off: Enter adds a line, and Shift+Enter runs the input. On: Enter runs complete input, and Shift+Enter adds a line. Ctrl+Enter always runs the input. |
| Show how long each input ran | On | Each cell shows its time. |
| Keep the transcript | On | The window saves the transcript in the `.vs` folder of the solution, and shows it again when the solution opens. |
| Fast Reset | On | A spare session process waits in the background, so Reset takes less than a second. The spare process uses memory. |
| Ask before Reset or Clear removes work | On | Before a reset, the window asks you to confirm when the session has the values of 10 or more cells, or values that took 30 seconds or more to make. Before Clear, it asks when the transcript has cells that are not saved with Save as Script or Save as Notebook. |
| Cells in scripts | On | A `// %%` line in an `.fsx` file starts a cell, with a bar of commands. When off, the cell commands and keys do not work. |
| Ctrl+Enter and Shift+Enter run cells | On | In an `.fsx` file with cells, Ctrl+Enter runs the cell at the caret, and Shift+Enter runs it and goes to the next cell. |
| Compile for debugging (--debug+ --optimize-) | On | Breakpoints in scripts work when the debugger is attached. Applies to the next session. |
| Startup script | (empty) | An `.fsx` file that runs when a session starts (`--use`). Environment variables expand. |
| More F# Interactive options | (empty) | Options as on the `dotnet fsi` command line, for example `--langversion:preview`. They apply to all the sessions, and to the next start. A session can also have its own options: see [More than one session](multiple-sessions.md). |
| Lines of console output shown per input | 5000 | A cell shows the last lines of a longer output. You can open all of the output in an editor. |

The settings that apply to the next session have an effect after you click Reset.
