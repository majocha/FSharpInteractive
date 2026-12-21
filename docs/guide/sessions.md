# Sessions

The session is a separate .NET process. It runs your code and keeps its values. If your code stops the
process, Visual Studio continues to work, and the next code starts a new session.

## Stop code

Click **Stop** on the toolbar, or click **Stop** on the running cell. The session stops the code and keeps
its values. When more than one cell runs, for example with **Run to here**, Stop ends the whole run: the cells
that wait do not run.

Stop also cancels each F# `async` that has no cancellation token of its own, for example an `async` that
the code started with `Async.Start` or `Async.RunSynchronously`. This includes an `async` from an earlier
cell, for example a `MailboxProcessor` without a token. Stop cannot stop a `task` or a thread that the code
started. To stop all of them, click **Reset**.

## Reset

Click **Reset** on the toolbar. The session ends, and a new session starts. All the values go away.

If the session has the values of 10 or more cells, or values that took 30 seconds or more to make, Reset
asks you to confirm first. To stop this question, turn off "Ask before Reset or Clear removes work" in the
[settings](settings.md).

After a Reset, the notice in the transcript has a link, for example **Run the 3 cells again (1.2 s)**. The
time is how long the cells ran before. The link
runs the cells that made values in the session before the Reset. The cells run in their order, and the
values come back. The link works one time.

Reset is fast: a spare session process starts in the background and waits. So Reset takes less than a
second. The spare process uses memory. To stop the spare process, turn off "Fast Reset" in the
[settings](settings.md).

After a Reset, the [script cells](script-cells.md) show **earlier session**, because their values are not
in the new session. In the transcript, the cells from before the Reset keep the tables, charts and rows that
you opened. To open others, run the cell again.

## The startup script

The startup script runs when a session starts. Set its path in "Startup script" in the
[settings](settings.md). Environment variables in the path expand, for example `%USERPROFILE%\init.fsx`.

## The F# language version

The session uses the F# language of the .NET SDK that your folder uses. The `global.json` file of the
folder, or of a folder above it, selects the SDK, as for `dotnet build`. Thus code that runs in the
session also builds.

The compiler of the session can be newer than the compiler of the SDK. Then the session gets the older
language version with `--langversion`. The start notice shows it, for example
"F# 10.0 of SDK 10.0.405", and the status at the top of the window shows "F# 10.0". The session still runs on the newest .NET runtime that is installed.

- To use the newest language anyway, add `--langversion:latest` to "More F# Interactive options". Your
  `--langversion` always wins.
- When `global.json` names an SDK that is not installed, or an SDK that is newer than the session's
  compiler, the window shows a warning one time. After you install the SDK, click Reset.
- The language version applies when the session starts. After you open a solution with a different SDK,
  click Reset.

## Session options

"More F# Interactive options" adds options as on the `dotnet fsi` command line. For example:

```text
--langversion:preview --define:INTERACTIVE
```

The options apply to the next session. To use them now, click Reset.

To give one session its own options, or to have more than one session, see
[More than one session](multiple-sessions.md).

## The working folder

The working folder of the session is the folder of the script that the code came from. For code from the
input box, it is the folder of the last script. The line under the input box shows the folder.

A session starts in the folder of the solution, or of the folder that you opened with Open Folder. Without
a solution or a folder, it starts in your user profile. When you open or close a solution or a folder, the
session goes to the new folder and keeps its values. The next code from the input box runs there. Code
that runs during the change keeps its folder until it ends.

## Console input

When code reads from the console (for example `Console.ReadLine()`), the cell shows an input field. Type
the text, and press Enter. Esc sends the end of the input.

When you ran the code from the input box, the field gets the keyboard focus. When you sent the code from an
editor, the focus stays in the editor: click the field to type.

## WinForms

The session references WinForms. A window that a cell shows stays open, and it answers between cells.

WPF does not work in the session yet, because of a limit in the F# compiler. The window tells you when
code uses WPF.
