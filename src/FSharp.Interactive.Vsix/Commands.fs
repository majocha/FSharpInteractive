/// Commands: send code from F# editors, run and debug scripts, open the window. With the
/// "replace built-in" option on, the old F# Interactive commands (Alt+Enter, Alt+', Ctrl+Alt+F,
/// Debug In Interactive) come here through a priority command target.
module FSharp.Interactive.Commands

open System
open System.ComponentModel.Design
open System.IO
open System.Threading.Tasks

open Microsoft.VisualStudio
open Microsoft.VisualStudio.ComponentModelHost
open Microsoft.VisualStudio.Editor
open Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion
open Microsoft.VisualStudio.OLE.Interop
open Microsoft.VisualStudio.Shell
open Microsoft.VisualStudio.Shell.Interop
open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.TextManager.Interop

open FSharp.Interactive.Editor
open FSharp.Interactive.Logic
open FSharp.Interactive.Ui

module Ids =
    /// This extension's commands (FSharpInteractive.vsct).
    let CmdSet = Guid("3f0c9a6e-7d2b-4c1e-9b8a-5e4d3c2b1a09")

    [<Literal>]
    let OpenWindow = 0x0100

    [<Literal>]
    let SendToInteractive = 0x0101

    [<Literal>]
    let SendLine = 0x0102

    [<Literal>]
    let RunScript = 0x0103

    [<Literal>]
    let DebugInInteractive = 0x0104

    [<Literal>]
    let Reset = 0x0105

    [<Literal>]
    let Interrupt = 0x0106

    [<Literal>]
    let Clear = 0x0107

    [<Literal>]
    let Evaluate = 0x0108

    [<Literal>]
    let LoadProject = 0x0109

    // Cells in scripts.
    [<Literal>]
    let RunCell = 0x010A

    [<Literal>]
    let RunCellAndNext = 0x010B

    [<Literal>]
    let RunCellsToHere = 0x010C

    [<Literal>]
    let RunAllCells = 0x010D

    [<Literal>]
    let AddCellMarker = 0x010E

    [<Literal>]
    let DebugCell = 0x010F
    let NewSession = 0x0110
    let RunInNewSession = 0x0111
    let SessionMenu = 0x1002
    /// The first of the items for the sessions in the editor's menu: one for each session.
    let SessionList = 0x0180
    let SessionListSize = 64

    // The commands of the built-in F# Interactive.
    let VsStd11 = Guid("D63DB1F0-404E-4B21-9648-CA8D99245EC3")
    let ExecuteSelectionInInteractive = 0x18u
    let ExecuteLineInInteractive = 0x19u
    let InteractiveSessionInterrupt = 0x1Au
    let InteractiveSessionRestart = 0x1Bu
    let FsiPackageCmdSet = Guid("0be3b0d7-4fc2-45bf-a168-957e8a8834d0")
    let FsiToolWindow = 0x101u
    let InteractiveCmdSet = Guid("8B9BF77B-AF94-4588-8847-2EB2BFFD29EB")
    let DebugSelection = 0x01u

    /// The .NET (CoreCLR) debug engine.
    let CoreClrEngine = "{2E36F1D4-B23C-435D-AB41-18E608940038}"

type SendMode =
    /// The selection; without one, what the option says (block or line).
    | Selection
    | Line
    | File

let mutable private package: AsyncPackage = null

let private componentModel () = Package.GetGlobalService(typeof<SComponentModel>) :?> IComponentModel

let private dte () = Package.GetGlobalService(typeof<EnvDTE.DTE>) :?> EnvDTE80.DTE2

//-------------------------------------------------------------------------------------------------
// The window
//-------------------------------------------------------------------------------------------------

/// Shows the window of the session; `activate` moves the focus to it.
let showSession (session: SessionManager) (activate: bool) =
    ThreadHelper.ThrowIfNotOnUIThread()

    match package.FindToolWindow(typeof<InteractiveToolWindow>, (if isNull session then 0 else session.Id), true) with
    | :? InteractiveToolWindow as window when not (isNull window.Frame) ->
        let frame = window.Frame :?> IVsWindowFrame

        if activate then
            frame.Show() |> ignore
            match window.Control with
            | null -> ()
            | control -> control.FocusInput()
        else
            frame.ShowNoActivate() |> ignore

        Some window
    | _ -> None

/// Shows the window of the active session.
let showWindow (activate: bool) = showSession (Sessions.active ()) activate

//-------------------------------------------------------------------------------------------------
// The active F# editor
//-------------------------------------------------------------------------------------------------

/// The F# editor with the focus and its file, if any.
let activeFSharpView () : (IWpfTextView * string) option =
    try
        match Package.GetGlobalService(typeof<SVsTextManager>) with
        | :? IVsTextManager as manager ->
            let mutable vsView: IVsTextView = null

            if ErrorHandler.Succeeded(manager.GetActiveView(1, null, &vsView)) && not (isNull vsView) then
                let adapters = componentModel().GetService<IVsEditorAdaptersFactoryService>()

                match adapters.GetWpfTextView vsView with
                | null -> None
                | view when view.TextBuffer.ContentType.IsOfType ContentTypes.FSharp ->
                    match view.TextBuffer.Properties.TryGetProperty<ITextDocument> typeof<ITextDocument> with
                    | true, document -> Some(view, document.FilePath)
                    | _ -> None
                | _ -> None
            else
                None
        | _ -> None
    with e ->
        Log.exn "active view" e
        None

//-------------------------------------------------------------------------------------------------
// Debugging
//-------------------------------------------------------------------------------------------------

let mutable private attachedCheck = DateTime.MinValue
let mutable private debuggedCache: Set<int> = Set.empty

/// The VS debugger is attached to the session's process.
let isDebuggerAttached (session: SessionManager) =
    if (DateTime.Now - attachedCheck).TotalMilliseconds >= 900.0 then
        attachedCheck <- DateTime.Now

        debuggedCache <-
            try
                match dte().Debugger.DebuggedProcesses with
                | null -> Set.empty
                | processes -> processes |> Seq.cast<EnvDTE.Process> |> Seq.map _.ProcessID |> Set.ofSeq
            with _ ->
                Set.empty

    match (if isNull session then None else session.ProcessId) with
    | Some pid -> debuggedCache.Contains pid
    | None -> false

/// Completes when the session is ready (true) or did not start (false).
let private whenReady (session: SessionManager) =
    let ready = TaskCompletionSource<bool>()

    let check () =
        match session.State with
        | Ready
        | Busy -> ready.TrySetResult true |> ignore
        | Stopped -> ready.TrySetResult false |> ignore
        | Starting -> ()

    let subscription = session.StateChanged.Subscribe(fun _ -> check ())
    check ()
    ready.Task.ContinueWith(fun (t: Task<bool>) ->
        subscription.Dispose()
        t.Result)

type AttachResult =
    | Attached
    | NotAttached
    /// The session runs optimized code, and the user did not want the reset that the attach needs.
    | ResetDeclined

/// Attaches the debugger to the session, with debug information on: restarts the session when
/// it runs optimized code (its values are lost; the transcript says so). When the reset removes
/// much work, it asks first.
let attachDebugger (session: SessionManager) : Task<AttachResult> =
    task {
        if session.State = Stopped then
            session.Start()

        let! ready = whenReady session
        let needsReset = ready && not session.IsDebuggable

        if needsReset && not (Controls.confirmDebugReset session) then
            return ResetDeclined
        else

        let! ready =
            if needsReset then
                session.Reset(true)
                whenReady session
            else
                Task.FromResult ready

        match session.ProcessId with
        | Some pid when ready ->
            attachedCheck <- DateTime.MinValue

            if isDebuggerAttached session then
                return Attached
            else
                try
                    let debugger = dte().Debugger :?> EnvDTE80.Debugger2

                    match debugger.LocalProcesses |> Seq.cast<EnvDTE80.Process2> |> Seq.tryFind (fun p -> p.ProcessID = pid) with
                    | Some p -> p.Attach2(Ids.CoreClrEngine)
                    | None -> Log.write $"process {pid} not in the debugger's list"
                with e ->
                    Log.exn "attach" e

                // The attach is done when the debugger lists the process: code sent before that
                // would miss its breakpoints.
                let mutable attached = false
                let mutable tries = 0

                while not attached && tries < 100 do
                    attachedCheck <- DateTime.MinValue
                    attached <- isDebuggerAttached session

                    if not attached then
                        do! Task.Delay 100

                    tries <- tries + 1

                return (if attached then Attached else NotAttached)
        | _ -> return NotAttached
    }

let detachDebugger (session: SessionManager) =
    match session.ProcessId with
    | Some pid ->
        try
            match dte().Debugger.DebuggedProcesses with
            | null -> ()
            | processes ->
                for p in processes |> Seq.cast<EnvDTE.Process> do
                    if p.ProcessID = pid then
                        p.Detach(false)
        with e ->
            Log.exn "detach" e

        attachedCheck <- DateTime.MinValue
    | None -> ()

/// Each submission is its own module with the script as its document. In a module without code
/// on a breakpoint's line, VS binds the breakpoint to the next line with code: a breakpoint inside
/// `fib` also stops on `fib 20` when that runs as a later submission. When a breakpoint stops at
/// such a moved location and also has a location on its own line, this disables the moved
/// location and continues. A breakpoint on a line without any code keeps the usual behavior.
let private skipMovedBinding (reason: EnvDTE.dbgEventReason) (action: byref<EnvDTE.dbgExecutionAction>) =
    if reason = EnvDTE.dbgEventReason.dbgEventReasonBreakpoint then
        try
            let debugger = dte().Debugger

            let inSession =
                match debugger.CurrentProcess with
                | null -> false
                | current -> Sessions.list () |> List.exists (fun s -> s.ProcessId = Some current.ProcessID)

            match debugger.BreakpointLastHit with
            | null -> ()
            | hit when inSession ->
                match hit.Parent with
                | null -> ()
                | parent when hit.FileLine <> parent.FileLine ->
                    let exact =
                        parent.Children |> Seq.cast<EnvDTE.Breakpoint> |> Seq.exists (fun b -> b.FileLine = parent.FileLine)

                    if exact then
                        Log.write $"skipped a moved breakpoint location: line {parent.FileLine} bound at {hit.FileLine} in {hit.FunctionName}"
                        hit.Enabled <- false
                        action <- EnvDTE.dbgExecutionAction.dbgExecutionActionGo
                | _ -> ()
            | _ -> ()
        with e ->
            Log.exn "breakpoint filter" e

let mutable private debuggerEvents: EnvDTE.DebuggerEvents = null

let private saveDocument (path: string) =
    try
        for document in dte().Documents |> Seq.cast<EnvDTE.Document> do
            if String.Equals(document.FullName, path, StringComparison.OrdinalIgnoreCase) && not document.Saved then
                document.Save() |> ignore
    with e ->
        Log.exn "save" e

let private hasBreakpoint (path: string) (first: int) (last: int) =
    try
        dte().Debugger.Breakpoints
        |> Seq.cast<EnvDTE.Breakpoint>
        |> Seq.exists (fun b -> b.Enabled && String.Equals(b.File, path, StringComparison.OrdinalIgnoreCase) && b.FileLine >= first && b.FileLine <= last)
    with _ ->
        false

/// Adds a breakpoint on the first line of the code to send. It must exist before the code is
/// sent: the debugger binds breakpoints when the submission's module loads. Returns a function
/// that removes it when the cell finishes.
let private temporaryBreakpoint (path: string) (line: int) : Cell -> unit =
    try
        let added = dte().Debugger.Breakpoints.Add(File = path, Line = line)
        let breakpoints = added |> Seq.cast<EnvDTE.Breakpoint> |> Seq.toArray

        let remove () =
            for b in breakpoints do
                try
                    b.Delete()
                with _ ->
                    ()

        fun (cell: Cell) ->
            if cell.State.IsFinished then
                remove ()
            else
                cell.Changed.Add(fun () ->
                    if cell.State.IsFinished then
                        remove ())
    with e ->
        Log.exn "breakpoint" e
        ignore

//-------------------------------------------------------------------------------------------------
// Sending code
//-------------------------------------------------------------------------------------------------

/// The text to send from `view` and whether the caret moves past it afterwards.
let private sendSpan (view: IWpfTextView) (mode: SendMode) : (SnapshotSpan * bool) option =
    let snapshot = view.TextSnapshot
    let selection = view.Selection
    let caret = view.Caret.Position.BufferPosition
    let caretLine = caret.GetContainingLine()

    match mode with
    | File -> Some(SnapshotSpan(snapshot, 0, snapshot.Length), false)
    | Selection when not selection.IsEmpty ->
        let spans = selection.SelectedSpans
        Some(SnapshotSpan(spans[0].Start, spans[spans.Count - 1].End), false)
    | Line -> Some(caretLine.Extent, true)
    | Selection ->
        match Settings.current.SendWithoutSelection with
        | Settings.Line -> Some(caretLine.Extent, true)
        | Settings.Block ->
            let lines = [| for l in snapshot.Lines -> l.GetText() |]

            match Blocks.find lines caretLine.LineNumber with
            | Some(first, last) ->
                let start = snapshot.GetLineFromLineNumber(first).Start
                let finish = snapshot.GetLineFromLineNumber(last).End
                Some(SnapshotSpan(start, finish), true)
            | None -> None

let private moveCaretPast (view: IWpfTextView) (span: SnapshotSpan) =
    let snapshot = view.TextSnapshot
    let lines = [| for l in snapshot.Lines -> l.GetText() |]
    let last = snapshot.GetLineNumberFromPosition(max span.Start.Position (span.End.Position - (if span.Length > 0 then 1 else 0)))
    let next = Blocks.nextCodeLine lines last
    let line = snapshot.GetLineFromLineNumber next
    let text = line.GetText()
    let indent = text.Length - text.TrimStart().Length
    view.Caret.MoveTo(SnapshotPoint(snapshot, line.Start.Position + (if next = last then line.Length else indent))) |> ignore
    view.Selection.Clear()
    view.Caret.EnsureVisible()

let private run (view: IWpfTextView) (path: string) (span: SnapshotSpan) (debug: bool) =
    let snapshot = span.Snapshot
    let first = snapshot.GetLineNumberFromPosition span.Start.Position + 1
    let last = snapshot.GetLineNumberFromPosition(max span.Start.Position (span.End.Position - (if span.Length > 0 then 1 else 0))) + 1
    // A step of a pipeline (`|> List.map f`) continues the last result.
    let code = Submission.pipelineStep (span.GetText())
    let origin = Origin(path, first, last)
    // A script stays with the session where it ran first.
    let session = Sessions.forScript path
    Sessions.assign path session
    showSession session false |> ignore
    let cell = session.Execute(code, origin, debug)

    match InlineResults.TryGet view with
    | null -> ()
    | results -> results.Sent(cell, span)

    match CellBar.TryGet view with
    | null -> ()
    | bar -> bar.Sent(session, cell, span)

    cell

/// Sends code from the active F# editor to the session.
let send (mode: SendMode) =
    match activeFSharpView () with
    | None -> ()
    | Some(view, path) ->
        match sendSpan view mode with
        | Some(span, move) when not (String.IsNullOrWhiteSpace(span.GetText())) ->
            run view path span false |> ignore

            if move && Settings.current.MoveCaretAfterSend then
                moveCaretPast view span
        | _ -> ()

/// Debug in F# Interactive: saves the file (so the debugger trusts its symbols), attaches the
/// debugger, waits until it is attached, stops on the first line unless a breakpoint is already
/// in the code, then runs it.
let private debugSpan (view: IWpfTextView) (path: string) (span: SnapshotSpan) =
    match span with
    | span when not (String.IsNullOrWhiteSpace(span.GetText())) ->
        saveDocument path
        let session = Sessions.forScript path
        Sessions.assign path session
        showSession session false |> ignore
        let tracking = span.Snapshot.CreateTrackingSpan(span.Span, SpanTrackingMode.EdgeInclusive)

        task {
            let! attached = attachDebugger session

            if attached = ResetDeclined then
                ()
            elif attached = NotAttached then
                VsShellUtilities.ShowMessageBox(
                    ServiceProvider.GlobalProvider,
                    "The debugger could not attach to the F# Interactive session. The F# Interactive log has details.",
                    "F# Interactive",
                    OLEMSGICON.OLEMSGICON_WARNING,
                    OLEMSGBUTTON.OLEMSGBUTTON_OK,
                    OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST
                )
                |> ignore
            else
                let span = tracking.GetSpan view.TextSnapshot
                let snapshot = span.Snapshot
                let lines = [| for l in snapshot.Lines -> l.GetText() |]
                let first = snapshot.GetLineNumberFromPosition span.Start.Position
                let last = snapshot.GetLineNumberFromPosition(max span.Start.Position (span.End.Position - 1))
                let codeLine = if String.IsNullOrWhiteSpace lines[first] then Blocks.nextCodeLine lines first else first
                let removeWhenDone =
                    if hasBreakpoint path (first + 1) (last + 1) then ignore
                    else temporaryBreakpoint path (codeLine + 1)

                run view path span true |> removeWhenDone
        }
        |> ignore
    | _ -> ()

let debug (mode: SendMode) =
    match activeFSharpView () with
    | None -> ()
    | Some(view, path) ->
        match sendSpan view mode with
        | Some(span, _) -> debugSpan view path span
        | None -> ()

//-------------------------------------------------------------------------------------------------
// Cells in scripts
//-------------------------------------------------------------------------------------------------

/// Runs cells of the script in `view`: `index` is the cell (None: the cell at the caret). In
/// notebook mode, a cell that ran before runs in the place of its last run in the window.
let runCells (view: IWpfTextView) (path: string) (kind: CellRun) (index: int option) =
    match CellBar.TryGet view with
    | null -> ()
    | bar ->
        let lines, cells = bar.Current
        let caretLine = view.Caret.Position.BufferPosition.GetContainingLine().LineNumber

        match index |> Option.orElse (ScriptCells.at cells caretLine) with
        | None -> ()
        | Some i ->
            match kind with
            | Debug -> if ScriptCells.hasCode lines cells[i] then debugSpan view path (bar.SpanOf cells[i])
            | _ ->
                let targets =
                    match kind with
                    | ToHere -> [ 0..i ]
                    | All -> [ 0 .. cells.Length - 1 ]
                    | _ -> [ i ]
                    |> List.filter (fun k -> ScriptCells.hasCode lines cells[k])

                if not targets.IsEmpty then
                    let session = Sessions.forScript path
                    Sessions.assign path session
                    showSession session false |> ignore
                    let batch = if targets.Length > 1 then session.NewBatch() else 0

                    for k in targets do
                        let c = cells[k]
                        let span = bar.SpanOf c
                        let code = span.GetText()
                        let origin = Origin(path, c.First + 1, c.Last + 1)

                        let inPlace =
                            match bar.Previous k with
                            | previous when session.Notebook && not (isNull previous) && Seq.contains previous session.Cells ->
                                session.RunInPlace(previous, code, origin)
                            | _ -> null

                        let cell = if isNull inPlace then session.Execute(code, origin, false) else inPlace
                        cell.Batch <- batch

                        match InlineResults.TryGet view with
                        | null -> ()
                        | results -> results.Sent(cell, span)

                        bar.Sent(session, cell, span)

                if kind = OneAndNext then
                    let snapshot = view.TextSnapshot

                    let line =
                        match ScriptCells.nextLine lines cells i with
                        | Some line -> snapshot.GetLineFromLineNumber(min line (snapshot.LineCount - 1))
                        | None -> snapshot.GetLineFromLineNumber(max cells[i].Last cells[i].Start)

                    view.Caret.MoveTo line.End |> ignore
                    view.Selection.Clear()
                    view.Caret.EnsureVisible()

/// The cells of the active editor's script, if it is an .fsx file with cells.
let private activeScriptWithCells () =
    match activeFSharpView () with
    | Some(view, path) when Settings.current.ScriptCells && path.EndsWith(".fsx", StringComparison.OrdinalIgnoreCase) ->
        match CellBar.TryGet view with
        | null -> None
        | bar ->
            let _, cells = bar.Current
            if cells.IsEmpty then None else Some(view, path)
    | _ -> None

let private runActiveCells (kind: CellRun) =
    match activeScriptWithCells () with
    | Some(view, path) -> runCells view path kind None
    | None -> ()

/// Adds a `// %%` line above the caret line (in a blank line: makes it the marker).
let private addCellMarker () =
    match activeFSharpView () with
    | Some(view, _) ->
        let line = view.Caret.Position.BufferPosition.GetContainingLine()
        let newLine = match line.GetLineBreakText() with "" -> Environment.NewLine | b -> b

        if String.IsNullOrWhiteSpace(line.GetText()) then
            view.TextBuffer.Replace(line.Extent.Span, "// %%") |> ignore
        else
            view.TextBuffer.Insert(line.Start.Position, "// %%" + newLine) |> ignore
    | None -> ()

/// Ctrl+Enter (Edit.LineOpenAbove) and Shift+Enter (Edit.BreakLine) in an .fsx file with cells,
/// when no completion list is open.
let private cellKey (group: Guid) (id: uint32) : CellRun option =
    if group <> VSConstants.VSStd2K || not Settings.current.ScriptCellKeys then
        None
    else
        let modifiers = System.Windows.Input.Keyboard.Modifiers
        let ctrlEnter = id = uint32 VSConstants.VSStd2KCmdID.OPENLINEABOVE && modifiers = System.Windows.Input.ModifierKeys.Control
        let shiftEnter = id = uint32 VSConstants.VSStd2KCmdID.RETURN && modifiers = System.Windows.Input.ModifierKeys.Shift

        if not (ctrlEnter || shiftEnter) then
            None
        else
            match activeScriptWithCells () with
            | Some(view, _) when not (componentModel().GetService<IAsyncCompletionBroker>().IsCompletionActive view) ->
                Some(if ctrlEnter then One else OneAndNext)
            | _ -> None

//-------------------------------------------------------------------------------------------------
// Commands
//-------------------------------------------------------------------------------------------------

/// FSharpInteractive.Evaluate in the Command Window: runs its argument as if it were typed in the
/// input. Without an argument, shows the window.
let evaluate (code: string) =
    if String.IsNullOrWhiteSpace code then
        showWindow true |> ignore
    else
        match showWindow false with
        | Some window when not (isNull window.Control) -> window.Control.Run code
        | _ -> Sessions.active().Execute(code, null, false) |> ignore

//-------------------------------------------------------------------------------------------------
// Load a project
//-------------------------------------------------------------------------------------------------

/// The project folder and the session generation that each project was loaded into.
/// The projects in the session, by full path: the project that the user loaded (this one, or one
/// that references it) and the session generation that loaded it.
let private loadedProjects = Collections.Generic.Dictionary<string, struct (string * int)>(StringComparer.OrdinalIgnoreCase)

/// The key of a project in a session.
let private projectKey (session: SessionManager) (path: string) = $"{session.Id}|{path}"

/// The loads that were told that a project was built again: the loaded project and the generation.
let private toldRebuilt = Collections.Generic.HashSet<struct (string * int)>()

/// A build that Load into F# Interactive itself started.
let mutable private loadBuilding = false

/// The end of the build that Load into F# Interactive started: true when it succeeded.
let mutable private loadBuildDone: TaskCompletionSource<bool> = null

/// The DTE event source must stay referenced, or its events stop.
let mutable private buildEvents: EnvDTE.BuildEvents = null

/// Runs `f` with the session's information: now, or when the session is ready.
let private whenSessionReady (session: SessionManager) (f: FSharp.Interactive.Protocol.InitializeResult -> unit) =
    match session.Info with
    | Some info -> f info
    | None ->
        let mutable subscription: IDisposable = null

        subscription <-
            session.StateChanged.Subscribe(fun _ ->
                match session.Info with
                | Some info ->
                    subscription.Dispose()
                    f info
                | None when session.State = Stopped -> subscription.Dispose()
                | None -> ())

/// Warns about assemblies built against a newer FSharp.Core than the session's: their calls to
/// functions that the session's FSharp.Core does not have fail.
let private checkFSharpCore (session: SessionManager) (projectName: string) (assemblies: string list) =
    let needed = [ for a in assemblies do match Projects.referencedFSharpCore a with Some v -> a, v | None -> () ]

    if not needed.IsEmpty then
        whenSessionReady session (fun info ->
            match Version.TryParse info.fsharpCoreVersion with
            | true, own ->
                for assembly, version in needed do
                    if Projects.needsNewerFSharpCore own version then
                        session.Notify(
                            NoticeKind.Warning,
                            $"{Path.GetFileName assembly} was built with FSharp.Core {version.Major}.{version.Minor}, and the session has FSharp.Core {own.Major}.{own.Minor}. Its calls to functions that FSharp.Core {own.Major}.{own.Minor} does not have fail with MissingMethodException. To prevent this, build {projectName} with FSharp.Core {own.Major}.{own.Minor} or older.",
                            ""
                        )
            | _ -> ())

/// A loaded project was built again: the session still has the old build.
let private projectBuilt (uniqueName: string) (success: bool) =
    if success && not loadBuilding then
        try
            let solution = dte().Solution.FullName
            let path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName solution, uniqueName))

            for session in Sessions.list () do
                match loadedProjects.TryGetValue(projectKey session path) with
                | true, struct (loaded, generation) when generation = session.Generation && session.State <> Stopped ->
                    // One notice for a load, also when it rebuilds several of the projects.
                    if toldRebuilt.Add(struct (projectKey session loaded, generation)) then
                        let name = Path.GetFileNameWithoutExtension path

                        session.Notify(
                            NoticeKind.Info,
                            $"{name} was built again, but the session has the build that was loaded before. To use the new build, load {loaded} again (this resets the session).",
                            ""
                        )
                | _ -> ()
        with e ->
            Log.exn "build event" e

let private projectNamed (name: string) : EnvDTE.Project option =
    let rec walk (p: EnvDTE.Project) =
        seq {
            if p.Kind = EnvDTE80.ProjectKinds.vsProjectKindSolutionFolder then
                for item in p.ProjectItems do
                    match item.SubProject with
                    | null -> ()
                    | sub -> yield! walk sub
            elif not (String.IsNullOrEmpty p.FullName) then
                yield p
        }

    seq {
        for p in dte().Solution.Projects do
            yield! walk p
    }
    // A name, or the path of the project file (a project dropped on the window).
    |> Seq.tryFind (fun p ->
        String.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)
        || String.Equals(p.FullName, name.Trim(), StringComparison.OrdinalIgnoreCase))

/// The project selected in Solution Explorer, or the active document's project.
let private selectedProject () : EnvDTE.Project option =
    match dte().ActiveSolutionProjects with
    | :? Array as a when a.Length > 0 ->
        match a.GetValue 0 with
        | :? EnvDTE.Project as p when not (String.IsNullOrEmpty p.FullName) -> Some p
        | _ -> None
    | _ -> None

let private property (properties: EnvDTE.Properties) (name: string) =
    try
        match properties.Item(name).Value with
        | null -> null
        | v -> string v
    with _ ->
        null

/// The assembly that the project's active configuration builds.
let private outputAssembly (p: EnvDTE.Project) =
    let directory = Path.GetDirectoryName p.FullName
    let outputPath = property p.ConfigurationManager.ActiveConfiguration.Properties "OutputPath"

    let fileName =
        match property p.Properties "OutputFileName" with
        | null
        | "" ->
            match property p.Properties "AssemblyName" with
            | null
            | "" -> p.Name + ".dll"
            | name -> name + ".dll"
        | name -> name

    if String.IsNullOrEmpty outputPath then None else Some(Path.GetFullPath(Path.Combine(directory, outputPath, fileName)))

/// Load Project into F# Interactive: builds the project, then references its packages and a copy of
/// its output in the session. `name` picks a project by name (for the Command Window); else the
/// selected one.
let loadProject (session: SessionManager) (name: string) =
    let window = showSession session true

    let fail text =
        Log.write ("load project: " + text)
        session.Notify(NoticeKind.Error, text, "")

    match (if String.IsNullOrWhiteSpace name then selectedProject () else projectNamed name) with
    | None ->
        fail (if String.IsNullOrWhiteSpace name then "Select a project in Solution Explorer to load it into F# Interactive." elif Path.IsPathRooted(name.Trim()) then $"{Path.GetFileName(name.Trim())} is not in the open solution. Open its solution to load it." else $"There is no project named {name.Trim()}.")
    | Some p ->
        let build = dte().Solution.SolutionBuild

        // A build of ours that ended without a build event (it did not start) must not block the next.
        if not (isNull loadBuildDone) && build.BuildState <> EnvDTE.vsBuildState.vsBuildStateInProgress then
            loadBuildDone.TrySetResult false |> ignore
            loadBuildDone <- null
            loadBuilding <- false

        if build.BuildState = EnvDTE.vsBuildState.vsBuildStateInProgress then
            fail $"A build is running now. Load {p.Name} again when it ends."
        else
            session.Notify(NoticeKind.Info, $"Building {p.Name}…", "")
            let built = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
            loadBuildDone <- built
            loadBuilding <- true

            // Visual Studio must stay usable during the build: the build does not wait, and the
            // load continues when the build event says that the build ended.
            let started =
                try
                    build.BuildProject(build.ActiveConfiguration.Name, p.UniqueName, false)
                    true
                with e ->
                    Log.exn "load project build" e
                    loadBuildDone <- null
                    loadBuilding <- false
                    fail $"Cannot build {p.Name}: {e.Message}"
                    false

            if started then
                let jtf = package.JoinableTaskFactory

                jtf.RunAsync(fun () ->
                    task {
                        try
                            let! succeeded = built.Task
                            do! jtf.SwitchToMainThreadAsync()

                            if not succeeded then
                                fail $"The build of {p.Name} failed or stopped. See the Error List."
                            else
                                match outputAssembly p with
                                | Some assembly when File.Exists assembly ->
                                    let framework = property p.Properties "TargetFrameworkMoniker"

                                    if not (isNull framework) && framework.StartsWith(".NETFramework", StringComparison.OrdinalIgnoreCase) then
                                        session.Notify(NoticeKind.Warning, $"{p.Name} is built for .NET Framework. F# Interactive runs on .NET, so some of its code can fail.", "")

                                    let projectName = p.Name
                                    let projectFile = Path.GetFullPath p.FullName

                                    // The project files and the copy of the build: file work, off the UI thread.
                                    let! projects, copy, packages, assemblies =
                                        Task.Run(fun () ->
                                            // The project and the projects that it references, each after the ones it needs.
                                            let projects = Projects.dependencyOrder projectFile (fun path -> try File.ReadAllText path with _ -> null)

                                            let root = Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "FSharpInteractive", "projects")
                                            let copy = Projects.shadowCopy root projectName (Path.GetDirectoryName assembly)

                                            // The packages of all the projects: the libraries need theirs too. The loaded
                                            // project's versions win.
                                            let packages =
                                                projects
                                                |> List.rev
                                                |> List.collect (fun (path, xml) -> Projects.packageReferences xml (Projects.centralVersions path))
                                                |> List.distinctBy (fun r -> r.Name.ToLowerInvariant())

                                            // The build copies the referenced projects' assemblies next to the project's own.
                                            let assemblies =
                                                [ for path, xml in projects do
                                                      if String.Equals(path, projectFile, StringComparison.OrdinalIgnoreCase) then
                                                          Path.Combine(copy, Path.GetFileName assembly)
                                                      else
                                                          let file = Path.Combine(copy, Projects.assemblyName path xml + ".dll")
                                                          if File.Exists file then file ]

                                            projects, copy, packages, assemblies)

                                    do! jtf.SwitchToMainThreadAsync()

                                    // The session cannot load a second build of an assembly with the same name.
                                    let again =
                                        projects
                                        |> List.exists (fun (path, _) ->
                                            match loadedProjects.TryGetValue(projectKey session path) with
                                            | true, struct (_, generation) -> generation = session.Generation && session.State <> Stopped
                                            | _ -> false)

                                    if again then
                                        session.Reset()
                                        session.Notify(NoticeKind.Info, $"The session was reset to load the new build of {projectName}.", "")

                                    let code = Projects.loadCode projectName packages assemblies

                                    match window with
                                    | Some w when not (isNull w.Control) -> w.Control.Run code
                                    | _ -> session.Execute(code, null, false) |> ignore

                                    for path, _ in projects do
                                        loadedProjects[projectKey session path] <- struct (projectName, session.Generation)

                                    checkFSharpCore session projectName assemblies
                                    Log.write $"load project: {projectName} from {copy}"
                                | Some assembly -> fail $"The build of {p.Name} has no {assembly}."
                                | None -> fail $"Cannot find the output of {p.Name}."
                        with e ->
                            Log.exn "load project" e
                            do! jtf.SwitchToMainThreadAsync()
                            fail $"Cannot load {p.Name}: {e.Message}"
                    }
                    :> Task)
                |> ignore

let private openSettings () =
    try
        dte().ExecuteCommand("Tools.Options", Settings.Category)
    with _ ->
        try
            dte().ExecuteCommand("Tools.Options")
        with e ->
            Log.exn "settings" e

/// The built-in F# Interactive's commands, taken over while the option is on.
type private PriorityTarget() =
    let handles (group: Guid) (id: uint32) =
        Settings.current.ReplaceBuiltIn
        && ((group = Ids.VsStd11
             && ((id = Ids.ExecuteSelectionInInteractive || id = Ids.ExecuteLineInInteractive) && (activeFSharpView ()).IsSome
                 || id = Ids.InteractiveSessionInterrupt
                 || id = Ids.InteractiveSessionRestart))
            || (group = Ids.FsiPackageCmdSet && id = Ids.FsiToolWindow)
            || (group = Ids.InteractiveCmdSet && id = Ids.DebugSelection && (activeFSharpView ()).IsSome))

    let isOurs (group: Guid) = group = Ids.VsStd11 || group = Ids.FsiPackageCmdSet || group = Ids.InteractiveCmdSet

    interface IOleCommandTarget with
        member _.QueryStatus(pguidCmdGroup: byref<Guid>, cCmds: uint32, prgCmds: OLECMD[], _pCmdText: nativeint) =
            if cCmds > 0u && (cellKey pguidCmdGroup prgCmds[0].cmdID).IsSome then
                prgCmds[0].cmdf <- uint32 (OLECMDF.OLECMDF_SUPPORTED ||| OLECMDF.OLECMDF_ENABLED)
                VSConstants.S_OK
            elif isOurs pguidCmdGroup && cCmds > 0u && handles pguidCmdGroup prgCmds[0].cmdID then
                prgCmds[0].cmdf <- uint32 (OLECMDF.OLECMDF_SUPPORTED ||| OLECMDF.OLECMDF_ENABLED)
                VSConstants.S_OK
            else
                int Constants.OLECMDERR_E_NOTSUPPORTED

        member _.Exec(pguidCmdGroup: byref<Guid>, nCmdID: uint32, _nCmdexecopt: uint32, _pvaIn: nativeint, _pvaOut: nativeint) =
            match cellKey pguidCmdGroup nCmdID with
            | Some kind ->
                (try runActiveCells kind with e -> Log.exn "cell key" e)
                VSConstants.S_OK
            | None ->
            if isOurs pguidCmdGroup && handles pguidCmdGroup nCmdID then
                try
                    let group = pguidCmdGroup

                    if group = Ids.VsStd11 then
                        if nCmdID = Ids.ExecuteSelectionInInteractive then send Selection
                        elif nCmdID = Ids.ExecuteLineInInteractive then send Line
                        elif nCmdID = Ids.InteractiveSessionInterrupt then Sessions.active().Interrupt()
                        else
                            let session = Sessions.active ()
                            if Controls.confirmReset session then session.Reset()
                    elif group = Ids.FsiPackageCmdSet then
                        showWindow true |> ignore
                    else
                        debug Selection
                with e ->
                    Log.exn "takeover" e

                VSConstants.S_OK
            else
                int Constants.OLECMDERR_E_NOTSUPPORTED

//-------------------------------------------------------------------------------------------------
// Sessions
//-------------------------------------------------------------------------------------------------

/// The file with the sessions whose windows were open when Visual Studio closed. Visual Studio
/// does not restore a tool window with more than one instance, so the extension does.
let private openWindowsFile =
    Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "FSharpInteractive", "windows.txt")

/// Visual Studio closes: keeps the ids of the sessions with a window.
let saveOpenWindows () =
    try
        let ids =
            [ for s in Sessions.list () do
                  match package.FindToolWindow(typeof<InteractiveToolWindow>, s.Id, false) with
                  | :? InteractiveToolWindow as w when not (isNull w.Frame) -> string s.Id
                  | _ -> () ]

        Directory.CreateDirectory(Path.GetDirectoryName openWindowsFile) |> ignore
        File.WriteAllText(openWindowsFile, String.Join(",", ids))
        Log.write ("open windows: " + String.Join(",", ids))
    with e ->
        Log.exn "save open windows" e

/// Visual Studio started: opens the windows that were open when it closed, without the focus.
let restoreOpenWindows () =
    try
        if File.Exists openWindowsFile then
            let ids =
                File.ReadAllText(openWindowsFile).Split([| ',' |], StringSplitOptions.RemoveEmptyEntries)
                |> Array.choose (fun t -> match Int32.TryParse(t.Trim()) with | true, n when n >= 0 -> Some n | _ -> None)
                |> Array.distinct
                |> Array.sort

            for id in ids do
                showSession (Sessions.get id) false |> ignore

            Log.write ("restored windows: " + String.Join(",", ids))
    with e ->
        Log.exn "restore open windows" e

/// Opens a new session in its own window.
let newSession () =
    let session = Sessions.get (Sessions.nextId ())
    showSession session true |> ignore

/// The user closed the window of the session, or the session's menu closed it: the session ends,
/// and its saved transcript goes.
let endSession (session: SessionManager) =
    // The window closes first and ends the session. The menu command then ends it again: once is enough.
    let current = not (isNull session) && (match Sessions.tryGet session.Id with Some s -> obj.ReferenceEquals(s, session) | None -> false)

    if current && session.Id <> 0 then
        Log.write $"session {session.Id} ends"

        match TranscriptStore.For session with
        | null -> ()
        | store -> store.Forget()

        // A new session can get the same id later: it must not find the projects of this one.
        let prefix = $"{session.Id}|"

        for key in loadedProjects.Keys |> Seq.filter (fun k -> k.StartsWith(prefix, StringComparison.Ordinal)) |> Seq.toArray do
            loadedProjects.Remove key |> ignore

        toldRebuilt.RemoveWhere(fun struct (key, _) -> key.StartsWith(prefix, StringComparison.Ordinal)) |> ignore
        Sessions.remove session

/// Closes the window of the session; the session ends.
let closeSession (session: SessionManager) =
    if not (isNull session) && session.Id <> 0 then
        match package.FindToolWindow(typeof<InteractiveToolWindow>, session.Id, false) with
        | :? InteractiveToolWindow as window when not (isNull window.Frame) ->
            (window.Frame :?> IVsWindowFrame).CloseFrame(uint32 __FRAMECLOSE.FRAMECLOSE_NoSave) |> ignore
        | _ -> ()

        endSession session

/// Asks for the name and the options of the session.
let editSession (session: SessionManager) =
    let note = if session.State = Stopped then "" else "New options apply after a Reset."

    match SessionDialog.show "F# Interactive Session" "OK" session.Name session.Options note with
    | Some(name, options) ->
        session.Name <- (if String.IsNullOrWhiteSpace name then session.DefaultName else name)

        if options <> session.Options then
            session.Options <- options

            if session.State <> Stopped then
                session.Notify(NoticeKind.Info, "The new options apply after a Reset.", "")

        TranscriptStore.SessionsChanged()
    | None -> ()

/// The script of the active editor runs in a new session from now on.
let private runScriptInNewSession () =
    match activeFSharpView () with
    | Some(_, path) ->
        let session = Sessions.get (Sessions.nextId ())
        Sessions.assign path session
        showSession session false |> ignore
    | None -> ()

/// An item of the session list in the editor's menu: one command for many ids.
type private SessionListCommand(handler: EventHandler, query: EventHandler) =
    inherit OleMenuCommand(handler, null, query, CommandID(Ids.CmdSet, Ids.SessionList))

    override this.DynamicItemMatch(commandId: int) =
        if commandId >= Ids.SessionList && commandId < Ids.SessionList + Ids.SessionListSize
           && commandId - Ids.SessionList < Sessions.count () then
            this.MatchedCommandId <- commandId
            true
        else
            this.MatchedCommandId <- 0
            false

/// The editor's menu "F# Interactive Session": a check on the session of the script.
let private addSessionList (service: OleMenuCommandService) =
    let index (command: OleMenuCommand) =
        let id = if command.MatchedCommandId = 0 then Ids.SessionList else command.MatchedCommandId
        command.MatchedCommandId <- 0
        id - Ids.SessionList

    let script () =
        match activeFSharpView () with
        | Some(_, path) when path.EndsWith(".fsx", StringComparison.OrdinalIgnoreCase) -> Some path
        | _ -> None

    let query =
        EventHandler(fun sender _ ->
            let command = sender :?> OleMenuCommand
            let i = index command
            let sessions = Sessions.list ()

            match script () with
            | Some path when i < sessions.Length ->
                let session = sessions[i]
                command.Text <- session.Name
                command.Checked <- obj.ReferenceEquals(Sessions.forScript path, session)
                command.Visible <- true
                command.Enabled <- true
            | _ -> command.Visible <- false)

    let invoke =
        EventHandler(fun sender _ ->
            try
                let command = sender :?> OleMenuCommand
                let i = index command
                let sessions = Sessions.list ()

                match script () with
                | Some path when i < sessions.Length ->
                    Sessions.assign path sessions[i]
                    showSession sessions[i] false |> ignore
                | _ -> ()
            with e ->
                Log.exn "session list" e)

    service.AddCommand(SessionListCommand(invoke, query))

    let menu = OleMenuCommand((fun _ _ -> ()), CommandID(Ids.CmdSet, Ids.SessionMenu))

    menu.BeforeQueryStatus.Add(fun _ ->
        menu.Visible <- (script ()).IsSome
        menu.Enabled <- menu.Visible)

    service.AddCommand menu

let private addCommand (service: OleMenuCommandService) (id: int) (handler: unit -> unit) (status: (OleMenuCommand -> unit) option) =
    let command = OleMenuCommand((fun _ _ -> (try handler () with e -> Log.exn $"command {id}" e)), CommandID(Ids.CmdSet, id))

    match status with
    | Some update -> command.BeforeQueryStatus.Add(fun _ -> update command)
    | None -> ()

    service.AddCommand command

/// Registers the commands and the takeover. Call on the UI thread.
let initialize (owner: AsyncPackage) (service: OleMenuCommandService) =
    ThreadHelper.ThrowIfNotOnUIThread()
    package <- owner

    try
        buildEvents <- dte().Events.BuildEvents
        buildEvents.add_OnBuildProjConfigDone(fun project _ _ _ success -> projectBuilt project success)

        // The end of the build that Load into F# Interactive started.
        buildEvents.add_OnBuildDone(fun _ _ ->
            match loadBuildDone with
            | null -> ()
            | done' ->
                loadBuildDone <- null
                loadBuilding <- false
                done'.TrySetResult(try dte().Solution.SolutionBuild.LastBuildInfo = 0 with _ -> false) |> ignore)
    with e ->
        Log.exn "build events" e

    let inFSharpEditor (command: OleMenuCommand) =
        let visible = (activeFSharpView ()).IsSome
        command.Visible <- visible
        command.Enabled <- visible

    let notTakenOver (command: OleMenuCommand) =
        // With the takeover on, the shell's own "Execute In Interactive" items do this.
        let visible = (activeFSharpView ()).IsSome && not Settings.current.ReplaceBuiltIn
        command.Visible <- visible
        command.Enabled <- visible

    let inScript (command: OleMenuCommand) =
        let visible =
            match activeFSharpView () with
            | Some(_, path) -> path.EndsWith(".fsx", StringComparison.OrdinalIgnoreCase)
            | None -> false

        command.Visible <- visible
        command.Enabled <- visible

    addCommand service Ids.OpenWindow (fun () -> showWindow true |> ignore) None
    addCommand service Ids.SendToInteractive (fun () -> send Selection) (Some notTakenOver)
    addCommand service Ids.SendLine (fun () -> send Line) (Some notTakenOver)
    addCommand service Ids.RunScript (fun () -> send File) (Some inScript)
    addCommand service Ids.DebugInInteractive (fun () -> debug Selection) (Some notTakenOver)
    let withCells (command: OleMenuCommand) =
        let visible = (activeScriptWithCells ()).IsSome
        command.Visible <- visible
        command.Enabled <- visible

    addCommand service Ids.RunCell (fun () -> runActiveCells One) (Some withCells)
    addCommand service Ids.RunCellAndNext (fun () -> runActiveCells OneAndNext) (Some withCells)
    addCommand service Ids.RunCellsToHere (fun () -> runActiveCells ToHere) (Some withCells)
    addCommand service Ids.RunAllCells (fun () -> runActiveCells All) (Some withCells)
    addCommand service Ids.DebugCell (fun () -> runActiveCells Debug) (Some withCells)
    addCommand service Ids.AddCellMarker addCellMarker (Some inScript)
    addCommand service Ids.Reset (fun () -> let s = Sessions.active () in if Controls.confirmReset s then s.Reset()) None
    addCommand service Ids.Interrupt (fun () -> Sessions.active().Interrupt()) None
    addCommand service Ids.Clear (fun () -> Sessions.active().Clear()) None
    addCommand service Ids.NewSession newSession None
    addCommand service Ids.RunInNewSession runScriptInNewSession (Some inScript)
    addSessionList service

    let evaluateCommand =
        OleMenuCommand(
            (fun _ args ->
                try
                    match args with
                    | :? OleMenuCmdEventArgs as a ->
                        match a.InValue with
                        | :? string as code -> evaluate code
                        | _ -> evaluate ""
                    | _ -> evaluate ""
                with e ->
                    Log.exn "evaluate" e),
            CommandID(Ids.CmdSet, Ids.Evaluate),
            ParametersDescription = "$"
        )

    service.AddCommand evaluateCommand

    let loadProjectCommand =
        OleMenuCommand(
            (fun _ args ->
                try
                    match args with
                    | :? OleMenuCmdEventArgs as a ->
                        match a.InValue with
                        | :? string as name -> loadProject (Sessions.active ()) name
                        | _ -> loadProject (Sessions.active ()) ""
                    | _ -> loadProject (Sessions.active ()) ""
                with e ->
                    Log.exn "load project" e
                    Sessions.active().Notify(NoticeKind.Error, "Cannot load the project: " + e.Message, e.ToString())),
            CommandID(Ids.CmdSet, Ids.LoadProject),
            ParametersDescription = "$"
        )

    service.AddCommand loadProjectCommand
    ignore inFSharpEditor

    ToolWindowIds.host <-
        {
            AttachDebugger = fun session -> attachDebugger session |> ignore
            DetachDebugger = detachDebugger
            IsDebuggerAttached = isDebuggerAttached
            IsPausedInDebugger =
                fun session ->
                    try
                        isDebuggerAttached session && dte().Debugger.CurrentMode = EnvDTE.dbgDebugMode.dbgBreakMode
                    with _ ->
                        false
            OpenSettings = openSettings
            LoadProject = loadProject
            NewSession = newSession
            EditSession = editSession
            CloseSession = closeSession
        }

    ToolWindowIds.closed <- endSession

    // The window of the session that ran the cell, not of the active session.
    InlineResults.OnClick <-
        fun cell ->
            let session =
                Sessions.list ()
                |> List.tryFind (fun s -> s.Cells |> Seq.exists (fun c -> obj.ReferenceEquals(c, cell)))
                |> Option.defaultWith Sessions.active

            match showSession session true with
            | Some window when not (isNull window.Control) -> window.Control.Reveal cell
            | _ -> ()


    CellBar.OnRun <-
        fun view index kind ->
            try
                match view.TextBuffer.Properties.TryGetProperty<ITextDocument> typeof<ITextDocument> with
                | true, document -> runCells view document.FilePath kind (Some index)
                | _ -> ()
            with e ->
                Log.exn "cell bar" e

    try
        // Keep a reference: DTE events stop when their object is collected.
        debuggerEvents <- dte().Events.DebuggerEvents
        debuggerEvents.add_OnEnterBreakMode(EnvDTE._dispDebuggerEvents_OnEnterBreakModeEventHandler(fun reason action -> skipMovedBinding reason &action))
    with e ->
        Log.exn "debugger events" e

    match Package.GetGlobalService(typeof<SVsRegisterPriorityCommandTarget>) with
    | :? IVsRegisterPriorityCommandTarget as register ->
        let mutable cookie = 0u
        register.RegisterPriorityCommandTarget(0u, PriorityTarget(), &cookie) |> ignore
    | _ -> Log.write "no priority command target service"
