# Ideas from the F# Interactive issues in dotnet/fsharp

A survey of the open issues with the labels `Area-VS-FSI` and `Area-FSI` (December 2026), and what
this extension can do about them.

Related upstream work: Visual Studio has an opt-in F# Interactive window that uses the JSON-RPC server
mode of `dotnet fsi` ([dotnet/fsharp#20565](https://github.com/dotnet/fsharp/pull/20565) and
[dotnet/fsharp#20396](https://github.com/dotnet/fsharp/pull/20396), merged).
[dotnet/fsharp#20608](https://github.com/dotnet/fsharp/issues/20608) plans IntelliSense for that window.
The F# language server (`FSharp.Compiler.LanguageServer`) checks the input against the code that the
session ran. `dotnet fsi` sends only data: the code that stays in the session, the references and the
loaded files. The four pull requests are open (December 2026):
[#21266](https://github.com/dotnet/fsharp/pull/21266),
[#21267](https://github.com/dotnet/fsharp/pull/21267),
[#21268](https://github.com/dotnet/fsharp/pull/21268) and
[#21269](https://github.com/dotnet/fsharp/pull/21269). This extension asks the session itself
([DESIGN.md](DESIGN.md), "Inside the host").

## Done

| Problem | Issues | In this extension |
| --- | --- | --- |
| No IntelliSense or colors in the input | [#2161](https://github.com/dotnet/fsharp/issues/2161), [#2180](https://github.com/dotnet/fsharp/issues/2180), [#15712](https://github.com/dotnet/fsharp/issues/15712) | The input box is a VS editor: completion, Quick Info, errors as you type |
| Stop and Ctrl+C do not work | [#12652](https://github.com/dotnet/fsharp/issues/12652), [#9397](https://github.com/dotnet/fsharp/issues/9397) | Stop uses `ControlledExecution` |
| `#clear` | [#12646](https://github.com/dotnet/fsharp/issues/12646) | Handled in the window |
| Prompt noise, lost prompt | [#14717](https://github.com/dotnet/fsharp/issues/14717), [#14433](https://github.com/dotnet/fsharp/issues/14433), [#864](https://github.com/dotnet/fsharp/issues/864) | JSON-RPC with cell states |
| Wrong line numbers for sent code | [#18908](https://github.com/dotnet/fsharp/issues/18908) | `# line` directive; `__SOURCE_DIRECTORY__` is the script folder (host test) |
| Unicode in sent code | [#7733](https://github.com/dotnet/fsharp/issues/7733), [#8261](https://github.com/dotnet/fsharp/issues/8261) | JSON over the pipe (host test) |
| Stack traces are not links | [#6592](https://github.com/dotnet/fsharp/issues/6592) | The frames in your files are links below the exception |
| `Console.Clear` and progress output | [#5952](https://github.com/dotnet/fsharp/issues/5952), [#16742](https://github.com/dotnet/fsharp/issues/16742) | `\r`, `ESC[K`, `ESC[2J` and `ESC[H` work. `Console.Clear()` itself still fails: there is no console |
| Send a project to FSI | [#8764](https://github.com/dotnet/fsharp/issues/8764) | Load into F# Interactive |
| Export the session | [#17670](https://github.com/dotnet/fsharp/issues/17670) | Save as script (`.fsx`) or notebook (`.ipynb`, with outputs) |
| Send one step of a pipeline | [#14432](https://github.com/dotnet/fsharp/issues/14432), [#2033](https://github.com/dotnet/fsharp/issues/2033) | Code that starts with `\|>` runs as `it \|> ...` |
| Bytes are hard to read | [#17071](https://github.com/dotnet/fsharp/issues/17071) | A byte array has a hex table |
| An unterminated string or comment damages the session | [#830](https://github.com/dotnet/fsharp/issues/830), [#14160](https://github.com/dotnet/fsharp/issues/14160) | Does not occur here: each cell is parsed on its own (host test) |
| Breakpoints with Just My Code on | [#17306](https://github.com/dotnet/fsharp/issues/17306), [#17148](https://github.com/dotnet/fsharp/issues/17148) | Breakpoints bind and stop with Just My Code on (checked in VS). Locals stay empty: see below |
| Reset is slow | [#12636](https://github.com/dotnet/fsharp/issues/12636), [#17152](https://github.com/dotnet/fsharp/issues/17152) | A spare session process waits, so Reset takes less than 0.1 s (option "Fast Reset") |
| Relative `#i` package sources | [#12969](https://github.com/dotnet/fsharp/issues/12969) | A relative folder becomes a full path from the script's folder |
| WinForms scripts | [#13473](https://github.com/dotnet/fsharp/issues/13473), [#9417](https://github.com/dotnet/fsharp/issues/9417) | WinForms is referenced; windows stay open and answer between cells (the session thread dispatches messages) |
| Project references and their order (FS0074) | [#3600](https://github.com/dotnet/fsharp/issues/3600), [#9414](https://github.com/dotnet/fsharp/issues/9414), [#15641](https://github.com/dotnet/fsharp/issues/15641) | Loads the referenced projects first, with their packages; says when a loaded project builds again |
| A library built with a newer FSharp.Core fails | [#17307](https://github.com/dotnet/fsharp/issues/17307), [#15492](https://github.com/dotnet/fsharp/issues/15492), [#20038](https://github.com/dotnet/fsharp/issues/20038) | Load into F# Interactive warns, with the two versions |
| Paket and other dependency managers (`--compilertool`) | [#12895](https://github.com/dotnet/fsharp/issues/12895) | The setting "More F# Interactive options" gives `--compilertool:<folder>`. Tested with FSharp.DependencyManager.Paket 12.0.2: `#r "paket: nuget Newtonsoft.Json"` works |

## To do

| Idea | Issues | Where | Size |
| --- | --- | --- | --- |
| `#r "nuget:"` with authenticated feeds (credential providers). The restore runs `dotnet msbuild -restore` without prompts; a 401 or 403 now gets a hint on how to sign in. Needs a test with a private feed | [#11392](https://github.com/dotnet/fsharp/issues/11392), [#12874](https://github.com/dotnet/fsharp/issues/12874), [#10609](https://github.com/dotnet/fsharp/issues/10609) | host | medium |
| Output of background work goes to the cell that started it. Now the output of a task, a timer or an async that continues after its cell goes to the running cell, else to the newest cell (`OutputTarget` in `Logic/SessionCells.fs`). The host keeps the cell ID in an `AsyncLocal`, which `Task.Run`, `Async.Start`, threads and timers take with them. `window/output` sends the ID with the text. Output without an ID uses the rule of today. Make it an option, or use it only in Notebook mode | none | host, window | medium |
| Output that goes to the real stdout and stderr of the host shows in the cell. Examples are `printf` in a native DLL, and a child process that uses the same handles. Now this text goes only into the notice when the host stops or does not start (`collect` in `HostConnection.fs`, 64 K). `collect` can also give each line to `SessionManager.OnOutput`. Limits: the text comes in full lines, so `\r` progress shows late. Its order against the console output of .NET is not exact. The notice must keep the last stderr lines | none | window | small |

## Only the compiler can fix these

- Locals and Watch are empty in code that FSI compiled: [#14572](https://github.com/dotnet/fsharp/issues/14572), [#17308](https://github.com/dotnet/fsharp/issues/17308).
- A `#load` diamond makes two copies of a type: [#15701](https://github.com/dotnet/fsharp/issues/15701).
- `namespace` in interactive input: [#3409](https://github.com/dotnet/fsharp/issues/3409).
- Type providers get the wrong ResolutionFolder with `#r "nuget:"`: [#10865](https://github.com/dotnet/fsharp/issues/10865).
- WPF: no issue is about this conflict. The nearest is [#9417](https://github.com/dotnet/fsharp/issues/9417), a
  request for framework references (such as Windows Desktop) in scripts. F# Interactive always references
  `WindowsBase` from the .NET reference pack, which has one type. WPF's `WindowsBase` has the rest.
  `--noframework` does nothing in F# Interactive (`noFrameworkFlag` in `CompilerOptions.fs`, since
  [#15362](https://github.com/dotnet/fsharp/pull/15362)), and a `#r` of WPF's `WindowsBase` does not replace
  the default one (FS0193, FS1109). The host process already runs with the Windows Desktop framework, so a
  compiler fix is enough. The window shows a hint for this error.
