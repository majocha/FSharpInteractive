# Cells in scripts

A script cell is a part of an `.fsx` file that starts with a `// %%` line. You can run one cell, all the
cells to a cell, or all the cells. The script stays plain F#, so `dotnet fsi` can run it as usual.

![A script with cells: the bar on each // %% line, run numbers, and the stale mark](../images/script-cells.png)

## Make cells

A line that starts with `// %%` starts a cell. The text after `%%` is the title of the cell.

```fsharp
#r "nuget: FSharp.Data"

// %% Load the data
let data = [ 1..10 ]

// %% Squares
let squares = data |> List.map (fun n -> n * n)
squares |> List.sum
```

- The code before the first `// %%` line is a cell when it has code. In the example, the `#r` line is a cell.
- A cell ends at the next `// %%` line, or at the end of the file.
- A cell of comments only has no code to run. Its bar shows no commands.
- `/// %%` is a documentation comment, not a cell marker.

To add a marker, right-click in the editor and click **Add Cell Marker (// %%)**. The marker goes above
the line with the caret. On a blank line, the line becomes the marker.

This is the "percent" format of Jupytext and of VS Code. For example, `jupytext --to ipynb script.fsx`
makes a notebook from a script with cells.

## Run cells

| To | Do this |
| --- | --- |
| Run the cell at the caret | Press Ctrl+Enter, or click **Run** on the bar of the cell. |
| Run the cell, then go to the next cell | Press Shift+Enter. |
| Run the cells from the first one to this one | Click **Run to here** on the bar. |
| Run all the cells | Right-click and click **Run All Cells**. |
| Run the cell in the debugger | Click **Debug** on the bar. |

The editor menu (right-click) also has **Run Cell**, **Run Cells to Here**, **Run All Cells** and
**Debug Cell**. These items show only in `.fsx` files that have cells.

**Run to here** and **Run All Cells** run the cells in order. When a cell fails, the cells after it do not
run. Their cells in the window show "Not run: a cell above failed." **Stop** also ends the run, and the cells
show "Not run: the run was stopped."

Shift+Enter skips the cells that have no code. After the last cell, the caret stays at the end of it.

### When Ctrl+Enter and Shift+Enter run cells

The keys run cells only when all these conditions are true:

- The file is an `.fsx` file, and it has at least one `// %%` line.
- No completion list is open. When a list is open, the keys do what the list does.
- The setting "Ctrl+Enter and Shift+Enter run cells" is on.

In other files, Ctrl+Enter opens a line above, and Shift+Enter adds a line, as usual. To use other keys,
assign them to the commands `FSharpInteractive.RunCell` and `FSharpInteractive.RunCellAndNext` in
Tools > Options > Environment > Keyboard.

## The bar of a cell

Each `// %%` line has a bar at its end. The bar has the commands of the cell and the state of its last run.

| Part | Meaning |
| --- | --- |
| **Run**, **Run to here**, **Debug** | The commands of the cell. |
| `[12]` | The run number of the last run. The window shows the same number on the cell. |
| ✓ `· 15 ms` | The last run succeeded, and it took 15 ms. |
| ✗ `failed` | The last run failed. The end of the cell shows the error. |
| `queued`, `running…` | The cell waits for its turn, or it runs now. |
| `stopped` | The run started, and then you stopped it or reset the session. |
| `not run` | The cell did not run, because a cell above it failed, the run was stopped, or the session was reset first. |
| **stale** | A cell above this cell ran after it. The values of this cell can be out of date. |
| **edited** | The code of the cell changed after its last run. |
| **earlier session** | The session was reset after the run. The values of the cell are not in the session. |

The result of a cell also shows at the end of its last line, as for Alt+Enter. Click the result to show
its cell in the window of its session.

A run counts as a run of the cell when it is all the code of the cell. For example, if you select all
the lines of a cell and press Alt+Enter, the bar shows that run.

### Stale marks

A cell is stale when a cell above it ran after it. For example:

1. Run the cells A, B and C, in that order.
2. Change A, and run A again.

B and C are now stale. They used the old values of A. To make them current, click **Run to here** on C.

## Script cells and notebook mode

In [notebook mode](notebook-mode.md), a cell that ran before runs again in its place in the window. Its
old cell in the window changes to the new run. Without notebook mode, each run adds a new cell at the
end of the transcript.

**Debug** always adds a new cell, also in notebook mode.

## Settings

Tools > Options > Languages > F# > F# Interactive (Modern):

| Setting | Default | Effect |
| --- | --- | --- |
| Cells in scripts | On | Shows the bar on each `// %%` line. |
| Ctrl+Enter and Shift+Enter run cells | On | The keys run cells in `.fsx` files that have cells. |
