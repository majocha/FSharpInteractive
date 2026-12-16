# The window

![The F# Interactive window with cells, a table and the Values panel](../images/window.png)

## The toolbar

| Button | Effect |
| --- | --- |
| Run | Runs the code in the input box. |
| Stop | Stops the code that runs now. |
| Reset | Ends the session and starts a new one. The values go away. |
| Clear | Clears the transcript. The session keeps its values. When the transcript has cells that are not saved with Save as Script or Save as Notebook, Clear asks first. |
| **Values** | Shows the values of the session in a panel on the right. |
| **Debug** | Attaches the debugger to the session. See [Debugging](debugging.md). |
| **Notebook** | Turns [notebook mode](notebook-mode.md) on or off. |
| **⋯** | Save the session, copy the transcript, Reset with debugging on, Settings, and Open the log. |

The status at the right side shows the state of the session (Ready, Running, Starting), the .NET version,
and the F# version.

## Cells

Each run of code makes a cell. A cell shows:

- The run number, for example `[12]`.
- A link to the file and the lines that the code came from, for example `Demo.fsx:5–7`. Click the link to
  go to the code. While the file is open, the link follows your edits: when you add lines above the code,
  the link shows the new lines.
- The time that the code took.
- The code, with F# colors. When the cell ends, the names get the colors that the editor gives them: functions,
  types, modules, properties and the other names. The F# compiler of the session finds what each name is,
  before the code runs.
- The console output. ANSI colors, `\r` progress lines and clear screen (`ESC[2J`) work. A line longer
  than 1000 characters continues on the next line, as in a terminal 1000 characters wide. A long output
  shows its last lines, as a terminal does. A line above them tells how many lines are before them, with a
  link that opens all of the output in an editor. The editor gets the long lines without the breaks.
- The result: the values that the code made, for example `val xs: int list = [1; 2; 3]`.
- Errors, with links to the code. Exceptions, with their stack trace. Each line of your files in the stack
  trace is a link.

When code returns nothing, the dimmed `val it: unit = ()` shows that it finished.

The buttons at the top right of a cell are **Run again**, **Edit**, **Copy** and **⋯**. **Edit** puts the
code of the cell in the input box.

Point at the console output of a cell to get two buttons: copy the output, or open it in an editor.
A cell shows up to 5000 lines of output. To change this number, see [Settings](settings.md).

## Values

Lists, records and objects expand in place. Click the arrow before a value to open it.

- A collection of records shows as a table.
- A byte array shows as a hex table: offset, bytes, and text.
- A collection of numbers, of (x, y) pairs, or a map from numbers to numbers has a **chart** chip. Click
  it to draw a line chart. Point at the chart to see each value.

The **Values** panel shows all the values of the session. Click **Refresh** to read them again. The panel
also refreshes after each run.

Right-click a value to copy its value or its name. **Insert the name into the input** puts the name of
the value into the input box.

**Copy as F#** copies a `let` binding that makes the value again, for example `let answer = 42`. The
binding has all of the value, also the parts that the window does not show. Some values have no code,
for example a function or an object of a class: for them, the item is not available. The item is also
not available for a value with more than 20,000 characters of code. The binding has a type only when
the code needs it, for example `let empty: int list = []`.

**Copy all as F#** copies a binding for each value of the Values panel. A value without code gets a
comment in its place.

## Pictures

A value that is a `System.Drawing.Image` (from WinForms, ScottPlot and others) shows as a picture under
its cell. The bytes of a PNG, JPEG, GIF or BMP file also show as a picture. Right-click the picture to
copy it or to save it.

## The menu of the transcript

Right-click the transcript, or press Shift+F10, to open its menu. The menu has **Copy**, **Select All**,
**Quick Find**, **Copy the transcript** and **Clear**. **Copy** copies the selected text.

The menus of the window are Visual Studio menus. They show the keys of the commands, and each item has an
access key. For example, press C in the menu of the transcript to copy the transcript.

## Find in the transcript

1. Press Ctrl+F. This also works in the input box.
2. Type the text to find.

All the matches get a highlight, and the bar shows the position, for example "3 of 12".

| Key | Effect |
| --- | --- |
| Enter or F3 | Goes to the next match. |
| Shift+Enter or Shift+F3 | Goes to the previous match. |
| Esc | Closes the find bar. |

If you selected text in the transcript, that text is the first query.

## Drop files on the window

Drag a file from File Explorer or from Solution Explorer, and drop it on the window. The window puts code
in the input box, so you can change it before you run it.

| File | Code in the input box |
| --- | --- |
| `.fsx` or `.fs` | `#load` with the path of the file. |
| `.dll` | `#r` with the path of the file. |
| A project | The window loads the project. See [Projects and packages](projects-and-packages.md). |
| Another file | The path of the file, as a string. |

## The transcript after a restart

The window saves the transcript when you close Visual Studio. When the solution opens again, the transcript
shows again: code, output, results, errors, links to the source, and the tables, charts and pictures that
you opened. The window keeps pictures up to 2 MB.

The window saves the transcript in the `.vs` folder of the solution, or of the folder that you opened
with Open Folder. Without a solution or a folder, it saves it in `%LOCALAPPDATA%\FSharpInteractive`.

A value cannot go to a new process. So the restored cells have no values in the session. A line under the
restored cells says so, and it has two links:

- **Run all again** runs the cells that succeeded, in order, and makes the values again.
- **Remove** removes the restored cells.

A restored cell keeps its link to the source when the file still has its code. To stop saving the
transcript, turn off "Keep the transcript" in the [settings](settings.md).

## Save a session

Click **⋯** on the toolbar, and then click one of these items:

- **Save the session as a script…** saves the code that ran without errors as an `.fsx` file.
- **Save the session as a notebook…** saves an `.ipynb` file for Polyglot Notebooks or Jupyter. Each cell
  has its output, result and error.
- **Copy the transcript** copies all the text of the transcript.

## Directives

| Directive | Effect |
| --- | --- |
| `#clear` | Clears the transcript. |
| `#quit` or `#exit` | Ends the session. The next code starts a new session. |
| `#help` | Shows the help of F# Interactive as plain text. |
| `#time` | Shows how long each run takes. The window dims these lines. |

## The Command Window

`FSharpInteractive.Evaluate <code>` in the Command Window runs the code in the session. Without code, it
shows the window. To use a short name, type `alias fsi FSharpInteractive.Evaluate` once.
