# Practices

## Writing

- Write documentation, code comments and commit messages in Simplified Technical English (ASD-STE100).
  The owner's style: short sentences, one term for each concept, present tense.
- A comment tells why the code exists or which rule it keeps. It does not tell what the code does.
- Each source file starts with a `///` comment that tells its purpose.

## Commits

- The owner works on `main`. Commit only when the owner asks.
- A commit message has a summary line. Then a list of `- ` items tells what is true now, with the
  reason when it is not clear. See `git log` for examples.
- Do not add a `Co-Authored-By` line or other AI attribution.
- Do not commit files from `lode/tmp/`, screenshots or reports.

## Code

- Put logic that needs no VS or WPF in `src/FSharp.Interactive.Vsix/Logic/`. Add each new Logic file
  to the `.fsproj` of the package and of `tests/FSharp.Interactive.Logic.Tests`, and write tests
  for it.
- A rule for cells (order, batch, number, generation) goes into `Logic/SessionCells.fs` with a test.
  `SessionManager` has only the work with the process, the threads and the notices. Reason: a unit
  test cannot make a `SessionManager`, and a rule there needs a check in the Exp instance.
- Prefer a match, an active pattern, recursion or a `Seq` function to a mutable loop with flags.
- Code that runs for each key press or each cell (the lexer, the transcript) allocates only its result.
- Code that finds lines at column 0 (`Blocks`) must use the lexer for strings and comments of more than
  one line: their text can start at column 0.
- An editor adornment draws again at each `LayoutChanged`, that is, at each key press and scroll.
  Keep its elements, and make an element again only when its data changes. Do not read all of a
  cell's output for a summary: `TerminalText.PlainLines` reads only some lines.
- A subscription from a short-lived object to a long-lived source returns an `IDisposable`. Its
  owner disposes it ([DESIGN.md](../docs/DESIGN.md), "Subscriptions and lifetimes").
- At the start of Visual Studio, the package and the restored windows come before the solution or
  the folder. A switch closes the old solution before `VSPROPID_IsSolutionOpening` is true, and
  Open Folder has no event before the open. Code that needs the solution's place (the transcript
  file, the session's folder) runs in `Sessions.whenOpen`. Reason: before, the window showed the
  transcript without a solution, with its errors, while a solution opened, and the session started
  in the user's profile ([DESIGN.md](../docs/DESIGN.md), "More than one session").
- To check the order of the solution events, read `vsix.log`: "waiting for the solution or folder
  to open", "solution closed", "solution changed". The start window is off in the Exp instance, so
  a test there cannot show a solution that opens from the start window.
- A build that the user must see starts with
  `IVsSolutionBuildManager2.StartSimpleUpdateProjectConfiguration` and `fSuppressUI = 0`. Reason:
  DTE's `SolutionBuild.BuildProject` builds without UI. The status bar stays "Ready", and the Output
  window gets no Build pane. The DTE `BuildEvents` and `LastBuildInfo` work for both.
- Work that goes to the UI thread from another thread goes to the WPF dispatcher
  (`DispatcherSynchronizationContext`, Normal priority). Do not keep `SynchronizationContext.Current`
  after `SwitchToMainThreadAsync`: that is the context of a joinable task. After the task ends, a
  post to it waits for the main thread scheduler of VS, about 300 ms. The output of each cell
  came that late.
- Where the time of a submission goes: `printfn "hello"` takes 20 to 25 ms in the host after an
  idle time, as in `dotnet fsi`. This is the compiler. The pipe adds about 2 ms. The window must
  add only some ms more. To measure a stage, write `Stopwatch` times to the logs and type the code
  with the probe (`type:` and `keys:+{ENTER}`). Shift+Enter runs, Enter makes a new line.
- Work that the program can make without end (console output) has flow control from the host to
  the screen, and goes to the dispatcher at Background priority, below input. Reason: at Normal
  priority, a loop that prints kept the dispatcher queue full, and the click on Stop never came.
  `window/output` is a request: the window replies when its buffer has room
  ([DESIGN.md](../docs/DESIGN.md), "Flow control of the output").
- Output limits count lines and characters. Reason: output without line breaks is one line, and a
  limit of lines alone does not stop it. `TerminalText` keeps a long line as rows of 1000
  characters, and the view joins them without a break
  ([ux-decisions.md](window/ux-decisions.md)).
- Stop aborts only the evaluation thread. Code on other threads continues: the host also cancels
  the default async token, but a `task` or a thread runs until Reset.
- The cancellation of a token runs code of the user. Cancel the asyncs on a thread of its own, and do
  not wait for them: a handler that does not end keeps the session busy.
- The message loop between cells examines its signal after each message. Reason: a form that calls
  `Invalidate` in `Paint` always has one more message, and a loop until the queue is empty never ends.
- A value handle is correct only for the process that gave it. Each process starts at 1 again. Ask
  `SessionManager.HasValuesOf` before you use the handle of a cell. Reason: after a Reset, an old
  handle gives another value, and the transcript keeps it.
- The handlers of a finished cell run in `try`/`with`. A handler that throws must not keep the session busy.
  The drain of the output does the same, because the host waits for its reply.
- Do not put a lock around `ParseAndCheckInteraction` and the evaluation. Reason: completion then
  waits for the code that runs. The two are safe at the same time, also with `#r`
  ([DESIGN.md](../docs/DESIGN.md), "Inside the host"). When you update FSharp.Compiler.Service, run
  `ReferenceRaceTests.fs` more than one time: a race does not fail each run.
- In the host, user code that the window starts (expand, table, chart, variables) runs on its own
  thread with a time limit.
- A limit on the text of a value also counts the values that have no text. Reason: empty lists and
  arrays that contain the same array two times cost no characters, and the work had no end.
- `Values.describe` makes the "Copy as F#" code before the user asks. The menu disables the item for a
  value without code, and the rows of a saved transcript keep their code.
- Do not keep an answer that the user can change outside VS, for example that an SDK is missing.
- The WPF styles are XAML strings in `Ui/Controls.fs`, parsed at run time. F# has no XAML compiler.
- A link from an editor to a cell (the inline result) finds the cell with `Sessions.ofCell` at
  hover and at click. Clear, Delete and a run in place remove a cell, and the editor gets no event.
  For a cursor that changes, handle `QueryCursor` and do not set `Cursor`: the class handler of
  `Cursor` handles the event first.

## Checks

- Run the two test projects after a change of the host or of `Logic/`.
- Build the VSIX after a change of the package.
- No unit test covers the window. After a change of `Ui/`, deploy to the Exp instance and check it,
  or ask the owner to check it. Tell the owner what you did not check.

## Documentation

- A change that users see: update `README.md` and the page in `docs/guide/`. `README.md` is also the
  overview page on the Visual Studio Marketplace (`overview` in
  [publishManifest.json](../eng/publishManifest.json)) and on the Open VSIX Gallery (`readmeUrl` in
  [build.yml](../.github/workflows/build.yml)). The home page of the web site is
  [docs/index.md](../docs/index.md), and the short description is in
  [source.extension.vsixmanifest](../src/FSharp.Interactive.Vsix/source.extension.vsixmanifest).
- A change of how the extension works: update `docs/DESIGN.md`.
- Knowledge for the next agent session: update `lode/`.
