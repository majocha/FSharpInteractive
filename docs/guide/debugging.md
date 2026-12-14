# Debugging

You can stop on breakpoints in your scripts, step through the code, and look at the call stack.

![The debugger stopped in a script function that the window called](../images/debug.png)

## Debug code from the editor

1. Select the code in an `.fsx` file. Without a selection, the command uses the declaration at the caret.
2. Right-click and click **Debug In Interactive**.

The command does these steps:

1. It saves the file, so the debugger can use the symbols of the file.
2. It attaches the debugger to the session, and it waits until the debugger is attached.
3. It runs the code. The debugger stops on the first line of the code. If the code has breakpoints, the
   debugger stops on your breakpoints instead.

If the session runs optimized code, the command must reset the session before it attaches the debugger.
If the session has much work, the command asks you to confirm the Reset first.

For a `// %%` cell, click **Debug** on the bar of the cell. See [Cells in scripts](script-cells.md).

## Breakpoints in scripts

1. Click **Debug** on the toolbar of the window. The debugger attaches to the session.
2. Put breakpoints in your script.
3. Run the code with Alt+Enter, or from the input box.

The debugger stops on the breakpoints in the code that you run. It also stops in functions of a script
that a cell calls. Click **Debug** again to detach the debugger. The session continues.

When the debugger stops, the status of the window shows "Paused in the debugger".

## Wrong breakpoint locations

Each run is a separate module. So Visual Studio can bind a breakpoint to a wrong line in a later run. The
extension skips these locations, so the debugger does not stop on a wrong line.

## The window and the debug layout

Visual Studio has one window layout for debugging and one for design. When the F# Interactive window is
open, it stays open when debugging starts and when it stops. In each layout, the window goes where you put
it last in that layout.

## Settings for debugging

"Compile for debugging (--debug+ --optimize-)" is on by default. With this setting, breakpoints in scripts
work. The setting applies to the next session. To use it now, click Reset. To start one session with
debugging when the setting is off, click **⋯** > **Reset with debugging on**.

## Known problem

When the debugger stops in code that F# Interactive compiled, the Locals window can be empty, and the
debugger cannot read the local values. This is a problem in F# Interactive, not in this extension. Values
that a pipeline gets show in Locals, for example "Pipe #2 input".
