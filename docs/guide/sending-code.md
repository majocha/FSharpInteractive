# Code from the editor

You can run code from an F# editor (`.fsx` and `.fs` files) in the session.

## Commands

| Key | Command | Effect |
| --- | --- | --- |
| Alt+Enter | Execute In Interactive | Runs the selection. Without a selection, runs the declaration at the caret. |
| Alt+' | Execute Line In Interactive | Runs the line at the caret. |
| (menu) | Run Script in F# Interactive | Runs all the `.fsx` file. |
| (menu) | Debug in F# Interactive | Runs the code in the debugger. See [Debugging](debugging.md). |
| Ctrl+Enter, Shift+Enter | Run Cell | Runs a `// %%` cell. See [Cells in scripts](script-cells.md). |

These commands show the window when it is closed. They do not move the focus to it.

## The declaration at the caret

Without a selection, Alt+Enter runs the declaration at the caret: a `let`, a `type`, or an expression, with
its attributes and its comments. Then the caret goes to the next declaration, so you can press Alt+Enter
again. The declaration can contain strings and comments of more than one line, also when their text starts at
the start of the line.

To run the line at the caret instead, set "Without a selection, Alt+Enter sends" to "The line at the caret".
To keep the caret in its place, turn off "Move the caret to the next code after sending without a
selection". See [Settings](settings.md).

## Results in the editor

After a run, the result shows at the end of the code in the editor, for example `total: int = 55`. An
error or an exception shows there too. Point at the result to read all of it. Click it to show its cell
in the window of its session: the cell lights up for a moment.

When the cell is not in the transcript (after Clear or Delete), the result stays, but you cannot click
it. When you run the code again from the window, the result shows the new run.

- **earlier session**: the session was reset after the run. The result shows what the code gave, but
  its values are not in the session. Send the code again.
- **stopped**: the code started to run, and then you stopped it or reset the session.
- **not run**: the code did not run, because a cell above it failed, the run was stopped, or the session was reset first.

When you change the code, its result goes away.

![Results at the end of the code in the editor](../images/editor.png)

To turn off the results in the editor, turn off "Show results in the editor" in the [settings](settings.md).

## Pipelines one step at a time

Code that starts with `|>` continues the last result:

```fsharp
[ 1..10 ]
|> List.map (fun n -> n * n)
|> List.sum
```

1. Put the caret on the first line, and press Alt+'.
2. Press Alt+' on each `|>` line.

Each step shows its result. Each step uses the result of the step before it.

## The built-in F# Interactive

By default, the commands of the built-in F# Interactive use this window: Alt+Enter, Alt+', Ctrl+Alt+F,
Debug In Interactive, Stop, and Reset. To use the built-in window again, turn off "Replace the built-in F#
Interactive" in the [settings](settings.md). Then the editor menu has the items **Send to F# Interactive**,
**Send Line to F# Interactive** and **Debug in F# Interactive** for this window.
