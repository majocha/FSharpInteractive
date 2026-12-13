# More than one session

You can have more than one session at the same time. Each session is a separate process with its own
values, transcript, input box and options. Each session has its own F# Interactive window.

Use more than one session when:

- Two scripts need different versions of the same NuGet package.
- Code runs for a long time in one session, and you want to try code in a different session.
- One session needs different options, for example `--langversion:preview` or `--define:TEST`.

## Start a new session

Do one of these steps:

- Click **New session** on the toolbar of the window (the icon after **Notebook**).
- Click **⋯** > **New session**.
- Click View > Other Windows > **New F# Interactive Session**.

The new window is "F# Interactive 2", then "F# Interactive 3", and so on.

The session windows are usual Visual Studio tool windows. You can dock them as tabs, put them side by
side, or move them to a different monitor. Visual Studio keeps their places.

## Which session runs the code

- Code from a script goes to the session where the script ran first. The script stays with that session,
  also when a different window has the focus.
- A script that did not run yet goes to the active session. The active session is the session of the F#
  Interactive window that had the focus last.
- Code from the input box runs in the session of its window.
- The commands Reset, Stop and Clear, and the Command Window command `FSharpInteractive.Evaluate`, use the
  active session.

When there are two or more sessions, the bar of the first cell in a script shows the session of the script,
for example "in F# Interactive 2". See [Cells in scripts](script-cells.md).

## Move a script to a different session

1. Right-click in the script.
2. Click **F# Interactive Session**.
3. Click the session. The menu shows a check mark on the session of the script now.

To move the script to a new session, click **New Session** in the same menu.

The runs of the cells from the old session show **other session**, because their values are not in the new
session.

## Name and options of a session

1. Click **⋯** > **Rename the session and its options…**.
2. Type a name. The name shows in the title of the window.
3. Optional: type more F# Interactive options for this session, for example `--define:TEST`.
4. Click **OK**.

The options of the session apply after the next Reset. The "More F# Interactive options" in the
[settings](settings.md) apply to all the sessions, before the options of the session.

## Close a session

Close the window of the session, or click **⋯** > **Close the session**. The process stops, and the saved
transcript of the session goes away.

The first window, "F# Interactive", is different. When you close it, its session continues. When you
open the window again, it shows the same transcript.

## When Visual Studio starts again

The session windows that were open come back. Each session shows its saved transcript, with its name,
its options and its scripts. The values do not come back. To make them again, click **Run all again**.

The saved transcripts are for each solution. See [The window](window.md).

## Memory

Each session is a separate process. A session uses approximately 100–200 MB of memory. The spare process
of "Fast Reset" serves all the sessions that have no options of their own.
