namespace FSharp.Interactive

open System
open System.Collections.Generic
open System.IO
open System.Threading
open System.Threading.Tasks

open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic
open FSharp.Interactive.Logic.Terminal
open FSharp.Interactive.HostConnection

type CellState =
    | Queued
    | Running
    | Succeeded
    | Failed
    | Cancelled

    member s.IsFinished =
        match s with
        | Succeeded
        | Failed
        | Cancelled -> true
        | Queued
        | Running -> false

/// Where code sent from an editor came from. Lines are 1-based.
[<AllowNullLiteral>]
type Origin(path: string, firstLine: int, lastLine: int) =
    member _.Path = path
    member _.FirstLine = firstLine
    member _.LastLine = lastLine
    member _.Directory = Path.GetDirectoryName path

    /// The editor's own record of the sent text (InlineResults.fs).
    member val Anchor: obj = null with get, set

/// One submission and everything it printed.
[<AllowNullLiteral>]
type Cell(number: int, code: string, origin: Origin, debug: bool, maxLines: int) =
    let changed = Event<unit>()
    let outputArrived = Event<unit>()

    member _.Number = number
    member _.Code = code
    member _.Origin = origin
    member _.Debug = debug
    member val State = Queued with get, set
    member val Output = TerminalText(max 20000 (maxLines * 4))
    member val Result: ExecuteResult option = None with get, set
    member val Started = DateTime.MinValue with get, set

    /// A pending request of the program for a line of input.
    member val Input: TaskCompletionSource<string> = null with get, set

    member val InterruptRequested = false with get, set

    /// Notebook mode: the cells of one "Run to here" have the same batch (0 for none). When one
    /// fails, the cells after it do not run.
    member val Batch = 0 with get, set

    /// From the saved transcript of an earlier Visual Studio session: no live values behind it.
    member val Restored = false with get, set

    /// The values that the user opened, kept for the saved transcript: children, tables,
    /// charts and images, by handle.
    member val Children = Dictionary<int, ValueInfo[]>()
    member val Tables = Dictionary<int, TableResult>()
    member val Charts = Dictionary<int, ChartResult>()
    member val Images = Dictionary<int, ImageResult>()

    /// State, result or input request changed.
    [<CLIEvent>]
    member _.Changed = changed.Publish

    [<CLIEvent>]
    member _.OutputArrived = outputArrived.Publish

    member _.NotifyChanged() = changed.Trigger()
    member _.NotifyOutput() = outputArrived.Trigger()

    member this.ElapsedMilliseconds =
        match this.Result with
        | Some r -> r.elapsedMilliseconds
        | None when this.State = Running -> (DateTime.Now - this.Started).TotalMilliseconds
        | None -> 0.0

type NoticeKind =
    | Info
    | Warning
    | Error

/// A line in the transcript about the session itself: started, reset, ended.
type Notice = { Kind: NoticeKind; Text: string; Detail: string }

type SessionState =
    | Stopped
    | Starting
    | Ready
    | Busy

/// The F# Interactive session of this VS instance: its process, the queue of submissions and the
/// transcript. Members are called on the UI thread, and events are raised there.
[<Sealed; AllowNullLiteral>]
type SessionManager(ui: SynchronizationContext) =
    static let mutable instance: SessionManager = null

    let cells = List<Cell>()
    let queue = Queue<Cell>()
    let mutable connection: Connection option = None
    let mutable state = Stopped
    let mutable info: InitializeResult option = None
    let mutable running: Cell = null
    let mutable generation = 0
    let mutable number = 0
    let mutable lastSequence = 0L
    let mutable waitingFor: (int64 * TaskCompletionSource<unit>) option = None
    let mutable debuggable = false
    let mutable forceDebug = false
    let mutable workingDirectory: string = null

    // A spare session process with its arguments and folder: it starts after a session is ready,
    // and the next start takes it, so Reset does not wait for a new process. Its output goes to the
    // generation in the cell, which is set when it is taken.
    let mutable spare: (string[] * string * Task<Connection> * int ref) option = None

    // The folder that the taken spare must go to with the next cell: it started in another one.
    let mutable pendingDirectory: string = null

    let killSpare () =
        match spare with
        | Some(_, _, starting, _) ->
            spare <- None

            starting.ContinueWith(fun (t: Task<Connection>) -> if t.Status = TaskStatus.RanToCompletion then t.Result.Kill())
            |> ignore
        | None -> ()

    let stateChanged = Event<SessionState>()
    let cellAdded = Event<Cell>()
    let cellCompleted = Event<Cell>()
    let cleared = Event<unit>()
    let cellReplaced = Event<Cell * Cell>()
    let cellRemoved = Event<Cell>()
    let cellMoved = Event<Cell * Cell * bool>()
    let notebookChanged = Event<unit>()
    let mutable notebook = false
    let mutable batch = 0
    let transcriptChanged = Event<unit>()
    let noticeAdded = Event<Notice>()

    let post (f: unit -> unit) =
        ui.Post((fun _ -> try f () with e -> Log.exn "session" e), null)

    let setState s =
        state <- s
        Log.write ("state " + string s)
        stateChanged.Trigger s

    let notice kind text detail = noticeAdded.Trigger { Kind = kind; Text = text; Detail = detail }

    let rec finish (cell: Cell) (cellState: CellState) =
        cell.Output.Flush()
        cell.State <- cellState

        if not (isNull cell.Input) then
            cell.Input.TrySetResult null |> ignore
            cell.Input <- null

        // A handler that throws must not stop the session: it would stay busy.
        let safely (name: string) (f: unit -> unit) =
            try
                f ()
            with e ->
                Log.exn $"cell {name} handler" e

        safely "changed" cell.NotifyChanged
        safely "completed" (fun () -> cellCompleted.Trigger cell)
        safely "transcript" transcriptChanged.Trigger

        // Run to here stops at the first cell that fails, as a notebook does.
        if cellState = Failed && cell.Batch > 0 && queue.Count > 0 then
            let waiting = queue.ToArray()
            queue.Clear()

            for c in waiting do
                if c.Batch = cell.Batch then
                    c.Output.Write("Not run: a cell above failed.", true)
                    finish c Cancelled
                else
                    queue.Enqueue c

    let failCell (cell: Cell) (typeName: string) (message: string) (text: string) =
        cell.Result <-
            Some
                {
                    success = false
                    cancelled = false
                    diagnostics = [||]
                    error = { typeName = typeName; message = message; text = text }
                    echo = ""
                    values = [||]
                    elapsedMilliseconds = (if cell.State = Running then (DateTime.Now - cell.Started).TotalMilliseconds else 0.0)
                    workingDirectory = workingDirectory
                    outputSequence = 0L
                }

        finish cell Failed

    let cancelQueued (reason: string) =
        while queue.Count > 0 do
            let cell = queue.Dequeue()
            cell.Output.Write(reason, true)
            finish cell Cancelled

    let arguments () =
        let s = Settings.current
        debuggable <- s.ScriptDebugging || forceDebug

        [|
            if debuggable then
                "--debug+"
                "--optimize-"

            if not (String.IsNullOrWhiteSpace s.StartupScript) then
                "--use:" + Environment.ExpandEnvironmentVariables(s.StartupScript.Trim().Trim('"'))

            yield! Settings.splitArguments s.SessionArguments
        |]

    /// Output for no running cell (a background thread, a timer) goes to the newest cell.
    let outputTarget () =
        if not (isNull running) then
            running
        elif cells.Count > 0 then
            cells[cells.Count - 1]
        else
            number <- number + 1
            let cell = Cell(number, "", null, false, Settings.current.MaxOutputLines)
            cell.State <- Succeeded
            cells.Add cell
            cellAdded.Trigger cell
            cell

    member val InitialDirectory: Func<string> = Func<string>(fun () -> Environment.GetFolderPath Environment.SpecialFolder.UserProfile) with get, set

    static member Instance
        with get () = instance
        and set v = instance <- v

    member _.State = state
    member _.Info = info
    member _.Cells: IReadOnlyList<Cell> = cells
    member _.Running = running
    member _.WorkingDirectory = workingDirectory

    /// The process runs with debug information and without optimizations.
    member _.IsDebuggable = debuggable && connection.IsSome

    member _.ProcessId =
        match connection with
        | Some c -> Some c.ProcessId
        | None -> None

    /// The connection, for editor features, when the session is up.
    member _.Connection = connection

    /// The width of the transcript in characters: values are laid out to fit it.
    member val PrintWidth = 0 with get, set

    member this.SendPrintWidth() =
        match connection with
        | Some conn when this.PrintWidth > 0 ->
            conn.SetPrintWidth(this.PrintWidth).ContinueWith(fun (t: Task) -> if t.IsFaulted then Log.exn "print width" t.Exception)
            |> ignore
        | _ -> ()

    [<CLIEvent>]
    member _.StateChanged = stateChanged.Publish

    [<CLIEvent>]
    member _.CellAdded = cellAdded.Publish

    /// A cell finished: succeeded, failed or cancelled.
    [<CLIEvent>]
    member _.CellCompleted = cellCompleted.Publish

    [<CLIEvent>]
    member _.Cleared = cleared.Publish

    /// Notebook mode: a cell ran again in place. (the old cell, the new one)
    [<CLIEvent>]
    member _.CellReplaced = cellReplaced.Publish

    [<CLIEvent>]
    member _.CellRemoved = cellRemoved.Publish

    /// A cell changed places with its neighbor. (the cell, the neighbor, it went down)
    [<CLIEvent>]
    member _.CellMoved = cellMoved.Publish

    [<CLIEvent>]
    member _.NotebookChanged = notebookChanged.Publish

    /// Notebook mode: a cell runs again in its place (not as a new cell at the end), and the
    /// cells can run to a cell, move and be deleted.
    member _.Notebook
        with get () = notebook
        and set (value: bool) =
            if value <> notebook then
                notebook <- value
                notebookChanged.Trigger()
                transcriptChanged.Trigger()

    [<CLIEvent>]
    member _.NoticeAdded = noticeAdded.Publish

    /// Cells were added, finished or removed: time to save the transcript.
    [<CLIEvent>]
    member _.TranscriptChanged = transcriptChanged.Publish

    /// Shows a line in the transcript, outside the cells.
    member _.Notify(kind: NoticeKind, text: string, detail: string) = notice kind text detail

    /// Changes each time the session process ends or is replaced: what it loaded is gone.
    member _.Generation = generation

    member private this.OnOutput (gen: int) (n: OutputNotification) =
        post (fun () ->
            if gen = generation then
                lastSequence <- max lastSequence n.sequence
                let cell = outputTarget ()
                cell.Output.Write(n.text, n.stream = "err")
                cell.NotifyOutput()

                match waitingFor with
                | Some(target, signal) when lastSequence >= target -> signal.TrySetResult() |> ignore
                | _ -> ())

    member private this.OnReadLine (gen: int) () : Task<string> =
        let answer = TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously)

        post (fun () ->
            if gen = generation && not (isNull running) then
                running.Input <- answer
                running.NotifyChanged()
            else
                answer.TrySetResult null |> ignore)

        answer.Task

    member private this.OnExited (gen: int) (code: int) (stderr: string) =
        if gen = generation then
            connection <- None
            info <- None
            let details = stderr.Trim()

            if not (isNull running) then
                let cell = running
                running <- null
                failCell cell "Session ended" $"The session ended (exit code {code}) while this code ran." details

            cancelQueued "The session ended before this code ran."
            notice Error $"The F# Interactive session ended (exit code {code}). It starts again with the next code you run." details
            setState Stopped

    member private this.StartCore() =
        generation <- generation + 1
        let gen = generation
        lastSequence <- 0L
        setState Starting

        let directory =
            match workingDirectory with
            | null -> (try this.InitialDirectory.Invoke() with _ -> null)
            | d -> d

        let args = arguments ()
        let watch = Diagnostics.Stopwatch.StartNew()
        let fresh () = HostConnection.start args directory (this.OnOutput gen) (this.OnReadLine gen)

        let connect () : Task<Connection> =
            match spare with
            | Some(spareArgs, spareDirectory, starting, assigned) when spareArgs = args && not starting.IsFaulted && not starting.IsCanceled ->
                spare <- None
                assigned.Value <- gen
                Log.write "start: the spare session"

                pendingDirectory <-
                    if String.Equals(spareDirectory, directory, StringComparison.OrdinalIgnoreCase) then null else directory

                task {
                    try
                        let! conn = starting

                        if conn.Exited.IsCompleted then
                            pendingDirectory <- null
                            return! fresh ()
                        else
                            return conn
                    with _ ->
                        pendingDirectory <- null
                        return! fresh ()
                }
            | _ ->
                killSpare ()
                fresh ()

        task {
            try
                let! conn = connect ()

                if gen <> generation then
                    conn.Kill()
                else
                    connection <- Some conn
                    this.SendPrintWidth()

                    conn.Exited.ContinueWith(fun (t: Task<int>) -> post (fun () -> this.OnExited gen t.Result conn.StandardError))
                    |> ignore

                    let! init = conn.Initialize()

                    if gen = generation then
                        info <- Some init
                        workingDirectory <- (if isNull pendingDirectory then init.workingDirectory else pendingDirectory)
                        let debugNote = if debuggable then " · debugging on" else ""
                        // The time from the start (or the Reset) to here: with a spare, the process started earlier.
                        let startup = Logic.Echo.elapsed (float watch.ElapsedMilliseconds)
                        notice Info $"Session started · {init.runtime} · F# {init.languageVersion} · {startup}{debugNote}" ""

                        if not (String.IsNullOrWhiteSpace init.startupOutput) || (not (isNull init.startupDiagnostics) && init.startupDiagnostics.Length > 0) then
                            let messages =
                                (if isNull init.startupDiagnostics then [||] else init.startupDiagnostics)
                                |> Array.map (fun d -> $"{Path.GetFileName d.fileName}({d.startLine},{d.startColumn + 1}): {d.severity} FS{d.code:D4}: {d.message}")

                            let detail = String.Join(Environment.NewLine, Array.append [| init.startupOutput.TrimEnd() |] messages).Trim()
                            notice (if messages.Length > 0 then Warning else Info) "The startup script ran." detail

                        setState Ready
                        this.RunNext()
                        this.PrepareSpare(args, directory)
            with e ->
                if gen = generation then
                    Log.exn "start" e
                    connection |> Option.iter _.Kill()
                    connection <- None
                    let message = (match e with :? AggregateException as a -> a.InnerException | e -> e).Message
                    notice Error "F# Interactive did not start." message
                    cancelQueued "The session did not start."
                    setState Stopped
        }
        |> ignore

    member private this.RunNext() =
        match state, connection with
        | Ready, Some conn when queue.Count > 0 && (Submission.localDirective (queue.Peek().Code)).IsSome ->
            let cell = queue.Dequeue()
            cell.Started <- DateTime.Now

            cell.Result <-
                Some
                    {
                        success = true
                        cancelled = false
                        diagnostics = [||]
                        error = Unchecked.defaultof<_>
                        echo = ""
                        values = [||]
                        elapsedMilliseconds = 0.0
                        workingDirectory = workingDirectory
                        outputSequence = 0L
                    }

            match Submission.localDirective cell.Code with
            | Some Submission.Quit ->
                cell.Output.Write("The session ended.", false)
                finish cell Succeeded
                generation <- generation + 1
                conn.Kill()
                connection <- None
                info <- None
                setState Stopped
                notice Info "Session ended. It starts again with the next code you run." ""

                if queue.Count > 0 then
                    this.StartCore()
            | _ ->
                finish cell Succeeded
                this.Clear()
                this.RunNext()

        | Ready, Some conn when queue.Count > 0 ->
            let cell = queue.Dequeue()
            let gen = generation
            running <- cell
            cell.State <- Running
            cell.Started <- DateTime.Now
            setState Busy
            cell.NotifyChanged()

            let request =
                match cell.Origin with
                // Debugging stops on breakpoints in the script, not on #dbgbreak in generated code.
                | null ->
                    let directory = pendingDirectory
                    pendingDirectory <- null
                    { code = cell.Code; sourcePath = null; startLine = 0; directory = directory; debugBreak = false }
                | origin ->
                    { code = cell.Code; sourcePath = origin.Path; startLine = origin.FirstLine; directory = origin.Directory; debugBreak = false }

            task {
                try
                    let! result = conn.Execute request

                    // Output notifications can arrive after the reply: wait for them, a little.
                    if gen = generation && lastSequence < result.outputSequence then
                        let signal = TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously)
                        waitingFor <- Some(result.outputSequence, signal)
                        let! _ = Task.WhenAny(signal.Task, Task.Delay 2000)
                        waitingFor <- None

                    if gen = generation && obj.ReferenceEquals(running, cell) then
                        running <- null
                        workingDirectory <- result.workingDirectory
                        cell.Result <- Some result
                        finish cell (if result.success then Succeeded elif result.cancelled then Cancelled else Failed)
                        setState Ready
                        this.RunNext()
                with e ->
                    // A lost connection is reported by OnExited; anything else fails the cell.
                    if gen = generation && obj.ReferenceEquals(running, cell) && connection.IsSome then
                        do! Task.Delay 300

                        if gen = generation && obj.ReferenceEquals(running, cell) && connection.IsSome then
                            Log.exn "execute" e
                            running <- null
                            failCell cell (e.GetType().Name) e.Message (string e)
                            setState Ready
                            this.RunNext()
            }
            |> ignore
        | _ -> ()

    /// Starts a spare process for the next start, with the same arguments, if the options want one.
    member private this.PrepareSpare(args: string[], directory: string) =
        if Settings.current.FastReset && spare.IsNone then
            let assigned = ref -1
            let starting = HostConnection.start args directory (fun n -> this.OnOutput assigned.Value n) (fun () -> this.OnReadLine assigned.Value ())
            spare <- Some(args, directory, starting, assigned)

    /// Starts the session if it is not running.
    member this.Start() =
        if state = Stopped then
            this.StartCore()

    member private this.Kick() =
        match state with
        | Stopped -> this.StartCore()
        | Ready -> this.RunNext()
        | Starting
        | Busy -> ()

    /// Queues code to run; starts the session first if needed.
    member this.Execute(code: string, origin: Origin, debug: bool) =
        number <- number + 1
        let cell = Cell(number, code, origin, debug, Settings.current.MaxOutputLines)
        cells.Add cell
        queue.Enqueue cell
        cellAdded.Trigger cell
        this.Kick()
        cell

    /// Runs `code` in the place of a finished cell: a new cell with the next run number takes
    /// the old one's place. Null when the cell is not in the transcript or has not finished.
    member this.RunInPlace(cell: Cell, code: string, origin: Origin) : Cell =
        let i = cells.IndexOf cell

        if i < 0 || not cell.State.IsFinished then
            null
        else
            number <- number + 1
            let fresh = Cell(number, code, origin, false, Settings.current.MaxOutputLines)
            cells[i] <- fresh
            queue.Enqueue fresh
            cellReplaced.Trigger((cell, fresh))
            this.Kick()
            fresh

    /// Runs the cells from the first one to `cell`, in place and in order; with `restart`, in a
    /// new session. It stops at the first cell that fails. `origin` gives a cell's link to its
    /// source (null when the source changed).
    member this.RunToHere(cell: Cell, restart: bool, origin: Cell -> Origin) =
        let i = cells.IndexOf cell

        if i >= 0 then
            if restart then
                this.Reset()

            batch <- batch + 1

            let targets =
                [ for j in 0..i do
                      let c = cells[j]

                      if not (String.IsNullOrWhiteSpace c.Code) && (Submission.localDirective c.Code).IsNone && c.State.IsFinished then
                          c ]

            for c in targets do
                let fresh = this.RunInPlace(c, c.Code, origin c)

                if not (isNull fresh) then
                    fresh.Batch <- batch

    /// A new batch: the cells that have it stop running when one of them fails.
    member _.NewBatch() =
        batch <- batch + 1
        batch

    /// Removes a finished cell from the transcript.
    member _.Delete(cell: Cell) =
        if cell.State.IsFinished && cells.Remove cell then
            cellRemoved.Trigger cell
            transcriptChanged.Trigger()

    /// Moves a cell one place up (-1) or down (1).
    member _.Move(cell: Cell, delta: int) =
        let i = cells.IndexOf cell
        let j = i + delta

        if i >= 0 && j >= 0 && j < cells.Count then
            let other = cells[j]
            cells[i] <- other
            cells[j] <- cell
            cellMoved.Trigger((cell, other, delta > 0))
            transcriptChanged.Trigger()

    /// Asks the running code to stop.
    member _.Interrupt() =
        match connection, running with
        | Some conn, cell when not (isNull cell) ->
            cell.InterruptRequested <- true
            cell.NotifyChanged()

            conn.Interrupt().ContinueWith(fun (t: Task<InterruptResult>) ->
                if t.IsFaulted then
                    Log.exn "interrupt" t.Exception)
            |> ignore
        | _ -> ()

    /// Ends the process and starts a new one. With `debug`, the new one is debuggable whatever
    /// the options say.
    member this.Reset(?debug: bool) =
        forceDebug <- defaultArg debug forceDebug
        generation <- generation + 1

        match connection with
        | Some conn -> conn.Kill()
        | None -> ()

        connection <- None
        info <- None

        if not (isNull running) then
            let cell = running
            running <- null
            cell.Output.Write("The session was reset.", true)
            finish cell Cancelled

        cancelQueued "The session was reset before this code ran."
        notice Info "Session reset." ""
        this.StartCore()

    /// Answers the running program's request for a line of input.
    member _.ProvideInput(cell: Cell, text: string) =
        match cell.Input with
        | null -> ()
        | answer ->
            cell.Input <- null

            if not (isNull text) then
                cell.Output.Write(text + Environment.NewLine, false)

            cell.NotifyOutput()
            cell.NotifyChanged()
            answer.TrySetResult text |> ignore

    /// Removes finished cells from the transcript.
    member _.Clear() =
        cells.RemoveAll(fun c -> c.State.IsFinished) |> ignore
        cleared.Trigger()
        transcriptChanged.Trigger()

    /// Puts the cells of a saved transcript before the others. New cells get the next numbers.
    member _.AddRestored(restored: Cell list) =
        if not restored.IsEmpty then
            for c in restored do
                c.Restored <- true

            cells.InsertRange(0, restored)
            number <- max number (restored |> List.map _.Number |> List.max)
            cleared.Trigger()

    /// Removes the cells of the saved transcript.
    member _.RemoveRestored() =
        if cells.RemoveAll(fun c -> c.Restored) > 0 then
            cleared.Trigger()
            transcriptChanged.Trigger()

    /// Runs the code of the saved transcript again, in order, in place of its cells: the cells
    /// that succeeded. `origin` gives a cell's link to its source, or null when the source changed.
    member this.RunRestoredAgain(origin: Cell -> Origin) =
        // A notebook runs them in place.
        if notebook then
            match cells |> Seq.filter _.Restored |> Seq.tryLast with
            | Some last -> this.RunToHere(last, false, origin)
            | None -> ()
        else

        let again =
            [ for c in cells do
                  if c.Restored && c.State = Succeeded && not (String.IsNullOrWhiteSpace c.Code)
                     && (Submission.localDirective c.Code).IsNone then
                      c.Code, origin c ]

        this.RemoveRestored()

        for code, o in again do
            this.Execute(code, o, false) |> ignore

    member _.Shutdown() =
        generation <- generation + 1
        killSpare ()

        match connection with
        | Some conn -> conn.Kill()
        | None -> ()

        connection <- None
