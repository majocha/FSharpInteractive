# Keys

## Everywhere

| Key | Effect |
| --- | --- |
| Ctrl+Alt+F | Shows the F# Interactive window. |

## In an F# editor

| Key | Effect |
| --- | --- |
| Alt+Enter | Runs the selection, or the declaration at the caret. |
| Alt+' | Runs the line at the caret. |
| Ctrl+Enter | In an `.fsx` file with cells: runs the cell at the caret. |
| Shift+Enter | In an `.fsx` file with cells: runs the cell, and goes to the next cell. |

Alt+Enter, Alt+' and Ctrl+Alt+F use this window when "Replace the built-in F# Interactive" is on. Ctrl+Enter
and Shift+Enter run cells only when no completion list is open. See [Cells in scripts](script-cells.md).

## In the input box

These are the default keys. "Enter runs complete input" changes Enter and Shift+Enter. See
[The input box](input-box.md).

| Key | Effect |
| --- | --- |
| Shift+Enter | Runs the input. |
| Enter | Adds a line. After a final `;;`, runs the input. |
| Ctrl+Enter | Runs the input, also when it is not complete. |
| Up, Down | On the first or the last line: goes through the history. |
| Ctrl+Space | Opens the completion list. |
| Esc | Closes the completion list. Without a list: clears the input, or stops the edit of a cell. |
| Ctrl+F | Opens the find bar. |

## In the transcript

| Key | Effect |
| --- | --- |
| Ctrl+F | Opens the find bar. |
| Ctrl+C | Copies the selected text. |
| Ctrl+A | Selects all the transcript. |
| Shift+F10 or the Menu key | Opens the menu of the transcript, at the end of the selection. |
| Tab | Goes to the first button of a cell in view: Run again, Edit, Copy the code and ⋯. |

## On a button of a cell

The buttons of a cell show when the pointer or the keyboard focus is on the cell.

| Key | Effect |
| --- | --- |
| Tab, Shift+Tab | Goes to the next or the previous button, also in the next or the previous cell. After the last button, Tab goes to the input box. |
| Enter or Space | Clicks the button. |
| Shift+F10 or the Menu key | Opens the menu of the cell. |
| Esc | Goes back to the transcript. |

## In the Values panel

Click a value to give the panel the keyboard focus.

| Key | Effect |
| --- | --- |
| Up, Down | Goes to the previous or the next value. |
| Enter or Space | Opens or closes the value. |
| Shift+F10 or the Menu key | Opens the menu of the value. |

## In the find bar

| Key | Effect |
| --- | --- |
| Enter or F3 | Goes to the next match. |
| Shift+Enter or Shift+F3 | Goes to the previous match. |
| Esc | Closes the find bar. |

## Commands for your own keys

You can assign keys to these commands in Tools > Options > Environment > Keyboard:

| Command | Effect |
| --- | --- |
| `FSharpInteractive.Open` | Shows the window. |
| `FSharpInteractive.RunScript` | Runs the `.fsx` file. |
| `FSharpInteractive.RunCell` | Runs the cell at the caret. |
| `FSharpInteractive.RunCellAndNext` | Runs the cell, and goes to the next cell. |
| `FSharpInteractive.RunCellsToHere` | Runs the cells from the first one to the cell at the caret. |
| `FSharpInteractive.RunAllCells` | Runs all the cells. |
| `FSharpInteractive.DebugCell` | Runs the cell at the caret in the debugger. |
| `FSharpInteractive.AddCellMarker` | Adds a `// %%` line above the caret. |
| `FSharpInteractive.Reset` | Resets the session. |
| `FSharpInteractive.Stop` | Stops the code that runs now. |
| `FSharpInteractive.Clear` | Clears the transcript. |
| `FSharpInteractive.Evaluate` | Runs code from the Command Window. |
| `FSharpInteractive.LoadProject` | Loads a project into the active session. |
| `FSharpInteractive.NewSession` | Opens a new session in its own window. |
| `FSharpInteractive.RunScriptInNewSession` | Moves the script to a new session. |
