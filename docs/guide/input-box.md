# The input box

The input box at the bottom of the window is a Visual Studio editor. It has F# colors, completion,
Quick Info, smart indent, selection, undo, and multiple carets.

The colors are the colors of the F# editor, also for functions, types and modules. The session knows
the names of the code that ran before, so a function from an earlier cell has the function color. The
names get their colors about half a second after you stop typing.

## Signature help

When you type the arguments of a method or a function, a box shows its parameters. The parameter at
the caret is bold.

- A method call: type `(` or `,`, for example `System.Math.Max(`. The box shows all the overloads.
  Up and Down show the other overloads.
- An F# function: type a space after the function or after an argument, for example `List.map `.
  Functions from earlier cells work too.
- Esc closes the box. The next Esc clears the input.

## Run the input

By default, the keys work as in notebooks:

| Key | Effect |
| --- | --- |
| Shift+Enter | Runs the input. |
| Enter | Adds a line. |
| Enter after a final `;;` | Runs the input. |
| Ctrl+Enter | Runs the input, also when it is not complete. |
| Esc | Clears the input. If a completion list is open, Esc closes the list. |

The line under the input box shows the keys.

To have Enter run the input when it is complete, turn on "Enter runs complete input" in the
[settings](settings.md). Then Enter runs complete input, and Shift+Enter adds a line, as in the
F# Interactive console. Ctrl+Enter always runs the input.

## History

Press Up on the first line of the input box to get the code that you ran before. Press Down on the last
line to go forward. Type the start of the code first to find only the code that starts with that text.

## Errors before you run

The session checks the input while you type. It uses the values and types that the session has now. Errors
and warnings get squiggles. Point at a squiggle to read the message. The line under the input box names the
first error.

While the input is not complete, there are no squiggles.

![Squiggles in the input box for a type error and a name that is not defined](../images/errors.png)

## Completion

Completion shows the names of the session, of F#, and of the referenced assemblies. Press Ctrl+Space to
open the list. The list also opens when you type a letter or a dot. A space or an operator closes the list.

Point at a name to see its Quick Info: its type and its documentation.

## The size of the box

The input box grows with the code, up to half of the window.

- Drag the top edge of the box to make it taller. The box keeps that size.
- Double-click the top edge to size the box to the code again.

## Pipelines one step at a time

Code that starts with `|>` continues the last result. For example, `|> List.map f` runs as
`it |> List.map f`. Run the first line of a pipeline, and then run each `|>` line.

## Notebook edits

In [notebook mode](notebook-mode.md), **Edit** on a cell puts its code in the input box with a banner. The
next run changes that cell in its place. Esc stops the edit.
