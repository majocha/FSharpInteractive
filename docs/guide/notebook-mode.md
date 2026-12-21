# Notebook mode

In notebook mode, the transcript works as a notebook. A cell that runs again stays in its place. It does
not go to the end of the transcript.

![Notebook mode: a stale mark, and the banner of a cell that you edit](../images/notebook.png)

## Turn notebook mode on

Click **Notebook** on the toolbar of the window. Click it again to turn notebook mode off.

The window saves the mode with the transcript. When the solution opens again, the mode is the same.

## What changes

| Action | Without notebook mode | In notebook mode |
| --- | --- | --- |
| **Run again** on a cell | Adds a new cell at the end. | Runs the cell in its place. |
| **Edit** on a cell | Puts the code in the input box. | Puts the code in the input box with a banner. The next run changes the cell in its place. |
| The **⋯** menu of a cell | **Delete the cell**. | **Run to here**, **Restart and run to here**, **Move up**, **Move down**, **Delete the cell**. |
| Stale marks | None. | A cell gets a **stale** mark when a cell above it ran after it. |
| Run in a [script cell](script-cells.md) | Adds a new cell at the end. | Runs in the place of the last run of that script cell. |

A cell that runs in its place gets a new run number. For example, `[3]` becomes `[9]`.

## Edit a cell in its place

1. Click **Edit** (the pencil) on the cell.
2. Change the code in the input box.
3. Press Shift+Enter.

The banner above the input box shows "Editing cell [n]". To stop the edit, press Esc, or click **Cancel**
on the banner. The cell does not change.

When the code changes, the cell loses its link to the lines of its source file.

## Run to here

**Run to here** runs the cells from the first cell to this cell, in their places and in order.
**Restart and run to here** does the same in a new session. Use it to make all the values again from the
start.

When a cell fails, the cells after it do not run. They show "Not run: a cell above failed."
When you click **Stop**, the run ends too, and they show "Not run: the run was stopped."

These cells do not run again:

- Cells with no code.
- Cells that are not finished.
- Cells that are only `#clear`, `#quit` or `#exit`.

## Stale marks

A cell is stale when a cell above it ran after it. Its values can be out of date, because they came from
older values of the cells above it. To make a stale cell current, run it again, or click **Run to here**.

Restored cells (from an earlier Visual Studio session) and cells that did not finish do not count.

## Move and delete cells

**Move up** and **Move down** change the order of the cells in the transcript. They do not run the cells.
After a move, the stale marks show the cells that ran in a different order.

**Delete the cell** removes the cell from the transcript. The values that the cell made stay in the session.

## Values that stay

F# Interactive keeps all the values that ran. When a cell runs again, its new values hide the old values
with the same names. A deleted cell does not remove its values. To start with no values, use
**Restart and run to here**, or Reset.
