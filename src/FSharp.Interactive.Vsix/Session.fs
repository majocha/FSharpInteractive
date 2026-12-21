namespace FSharp.Interactive

open System
open System.Collections.Generic
open System.Diagnostics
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

/// Where code sent from an editor came from. Lines are 1-based. While the file is open, the lines
/// follow edits above the code (Editor/SourceLinks.fs).
[<AllowNullLiteral>]
type Origin(path: string, firstLine: int, lastLine: int) =
    let moved = Event<unit>()
    let mutable first = firstLine
    let mutable last = lastLine

    member _.Path = path
    member _.FirstLine = first
    member _.LastLine = last
    member _.Directory = Path.GetDirectoryName path

    /// An edit of the file moved the code to other lines.
    member _.MoveTo(firstLine: int, lastLine: int) =
        if firstLine <> first || lastLine <> last then
            first <- firstLine
            last <- lastLine
            moved.Trigger()

    [<CLIEvent>]
    member _.Moved = moved.Publish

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

    /// The cell started to run. A cancelled cell that did not start was not run: a cell above it
    /// failed, or a reset came first.
    member this.WasStarted = this.Started <> DateTime.MinValue

    /// A pending request of the program for a line of input.
    member val Input: TaskCompletionSource<string> = null with get, set

    member val InterruptRequested = false with get, set

    /// The cells of one run, for example "Run to here", have the same batch (0 for none). When one
    /// fails or the user stops it, the cells after it do not run.
    member val Batch = 0 with get, set

    /// From the saved transcript of an earlier Visual Studio session: no live values behind it.
    member val Restored = false with get, set

    /// The session process that ran the cell (SessionManager.Generation); 0 when no process ran it.
    member val Generation = 0 with get, set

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

/// A link at the end of a notice, for example "Run the 12 cells again" after a reset.
[<NoEquality; NoComparison>]
type NoticeLink = { Text: string; Tip: string; Run: unit -> unit }

/// A line in the transcript about the session itself: started, reset, ended.
[<NoEquality; NoComparison>]
type Notice = { Kind: NoticeKind; Text: string; Detail: string; Link: NoticeLink option }

type SessionState =
    | Stopped
    | Starting
    | Ready
    | Busy

/// The F# Interactive session of this VS instance: its process, the queue of submissions and the
/// transcript. Members are called on the UI thread, and events are raised there.
[<Sealed; AllowNullLiteral>]
/// A session: an F# Interactive process with its transcript. Each F# Interactive window has one;
/// `id` is the instance number of the window (0 for the first window).
type SessionManager(ui: SynchronizationContext, id: int) =
    static let mutable instance: SessionManager = null

    // A spare session process with its arguments and folder: it starts after a session is ready,
    // and the next start takes it, so Reset does not wait for a new process. All the sessions
    // share one spare with the default arguments. Its output goes to the session and the
    // generation in the cell, which are set when it is taken.
    static let mutable spare: (string[] * string * Task<Connection> * (SessionManager * int) ref) option = None

    static let killSpare () =
        match spare with
        | Some(_, _, starting, _) ->
            spare <- None

            starting.ContinueWith(fun (t: Task<Connection>) -> if t.Status = TaskStatus.RanToCompletion then t.Result.Kill())
            |> ignore
        | None -> ()

    let cells = List<Cell>()
    let queue = Queue<Cell>()
    let mutable connection: Connection option = None
    let mutable state = Stopped
    let mutable info: InitializeResult option = None
    let mutable running: Cell = null
    let mutable generation = 0
    let mutable number = 0
    // The generation of the last cell that the session process took (0: none).
    let mutable lastRunGeneration = 0
    let mutable lastSequence = 0L
    let mutable waitingFor: (int64 * TaskCompletionSource<unit>) option = None

    // Output from the host that is not in its cell yet, with the generation of its process. The
    // host waits for the reply to each part, and the reply waits while this has more than
    // incomingLimit characters. So a program that writes without end waits for the window: it
    // does not fill the memory or the dispatcher queue. Under the lock of `incoming`.
    let incoming = Queue<struct (int * OutputNotification)>()
    let mutable incomingSize = 0
    let mutable drainPosted = false
    let mutable incomingRoom: TaskCompletionSource<unit> = null
    let incomingLimit = 256 * 1024
    let mutable debuggable = false
    let mutable forceDebug = false
    let mutable workingDirectory: string = null

    // The folder that the taken spare must go to with the next cell: it started in another one.
    let mutable pendingDirectory: string = null

    // The last warning about the folder's .NET SDK that the window showed.
    let mutable sdkWarning = ""

    // "F# 10.0 of SDK 10.0.405" when the session uses the language of an older SDK.
    let mutable languageNote: string option = None

    let mutable name = if id = 0 then "F# Interactive" else $"F# Interactive {id + 1}"
    let nameChanged = Event<unit>()

    // More F# Interactive options for this session only.
    let mutable options = ""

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
    // The transcript has not changed since the last save (MarkSaved).
    let mutable saved = false
    do transcriptChanged.Publish.Add(fun () -> saved <- false)
    let noticeAdded = Event<Notice>()

    let post (f: unit -> unit) =
        ui.Post((fun _ -> try f () with e -> Log.exn "session" e), null)

    let setState s =
        // Each cell goes from Ready to Busy and back: only the other changes go to the log.
        match state, s with
        | Ready, Busy
        | Busy, Ready -> ()
        | _ -> Log.write ("state " + string s)

        state <- s
        stateChanged.Trigger s

    let notice kind text detail = noticeAdded.Trigger { Kind = kind; Text = text; Detail = detail; Link = None }

    /// Calls the handlers of an event of a cell. A handler that throws must not stop the session:
    /// it would stay busy, or the program would wait for good until its output has room.
    let safely (name: string) (f: unit -> unit) =
        try
            f ()
        with e ->
            Log.exn $"cell {name} handler" e

    let rec finish (cell: Cell) (cellState: CellState) =
        cell.Output.Flush()
        cell.State <- cellState

        if not (isNull cell.Input) then
            cell.Input.TrySetResult null |> ignore
            cell.Input <- null

        safely "changed" cell.NotifyChanged
        safely "completed" (fun () -> cellCompleted.Trigger cell)
        safely "transcript" transcriptChanged.Trigger

        // Run to here ends at the first cell that fails or that the user stops, as in a notebook.
        match Notebook.whyRunEnds (cellState = Failed) cell.InterruptRequested with
        | Some reason when cell.Batch > 0 && queue.Count > 0 ->
            let waiting = queue.ToArray()
            queue.Clear()

            for c in waiting do
                if c.Batch = cell.Batch then
                    c.Output.Write(reason, true)
                    finish c Cancelled
                else
                    queue.Enqueue c
        | _ -> ()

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
                    colors = null
                }

        finish cell Failed

    /// Ends the session process, if there is one, and forgets it and its information.
    let dropConnection () =
        match connection with
        | Some conn -> conn.Kill()
        | None -> ()

        connection <- None
        info <- None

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
            yield! Settings.splitArguments options
        |]

    /// Numbers start at 1 again when the transcript is empty and no cell ran in this session
    /// process. The process then has no values from the old numbers. In notebook mode, the
    /// cell bar ignores the runs of an earlier process, so the old numbers do not clash with
    /// the new ones.
    let restartNumbers () =
        if cells.Count = 0 && lastRunGeneration <> generation then
            number <- 0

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

    /// Moves the output that waits into its cells. It runs at Background priority, after input:
    /// at Normal priority, a program that writes without end kept the queue full, and the window
    /// did not get the click on Stop.
    let drainOutput () =
        let parts, room =
            lock incoming (fun () ->
                let parts = incoming.ToArray()
                incoming.Clear()
                incomingSize <- 0
                drainPosted <- false
                let room = incomingRoom
                incomingRoom <- null
                parts, room)

        let changed = HashSet<Cell>(HashIdentity.Reference)

        for struct (gen, n) in parts do
            if gen = generation then
                lastSequence <- max lastSequence n.sequence

                safely "output" (fun () ->
                    let cell = outputTarget ()
                    cell.Output.Write(n.text, n.stream = "err")
                    changed.Add cell |> ignore)

        for cell in changed do
            safely "output" cell.NotifyOutput

        match waitingFor with
        | Some(target, signal) when lastSequence >= target -> signal.TrySetResult() |> ignore
        | _ -> ()

        // The host waits for this reply: nothing above can throw past it.
        if not (isNull room) then
            room.TrySetResult() |> ignore

    member val InitialDirectory: Func<string> = Func<string>(fun () -> Environment.GetFolderPath Environment.SpecialFolder.UserProfile) with get, set

    /// The active session: the session of the F# Interactive window that had the focus last.
    static member Instance
        with get () = instance
        and set v = instance <- v

    /// Ends the spare session process (Visual Studio closes).
    static member KillSpare() = killSpare ()

    /// The instance number of the session's window.
    member _.Id = id

    /// The name of the session: the title of its window.
    member _.Name
        with get () = name
        and set (v: string) =
            let v = if String.IsNullOrWhiteSpace v then name else v.Trim()

            if v <> name then
                name <- v
                nameChanged.Trigger()

    member _.NameChanged = nameChanged.Publish

    /// The name of the session when the user did not give one.
    member _.DefaultName = if id = 0 then "F# Interactive" else $"F# Interactive {id + 1}"

    /// More F# Interactive options for this session only; they apply to the next start.
    member _.Options
        with get () = options
        and set (v: string) = options <- (if isNull v then "" else v.Trim())

    member _.State = state
    member _.Info = info

    /// "F# 10.0 of SDK 10.0.405" when the session uses the language of the folder's older SDK.
    member _.LanguageNote = languageNote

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
    /// The transcript has cells with code, and it changed after the last Save as Script or Save
    /// as Notebook. Clear asks first.
    member _.HasUnsavedWork = not saved && cells |> Seq.exists (fun c -> not (String.IsNullOrEmpty c.Code))

    /// Save as Script or Save as Notebook wrote the transcript.
    member _.MarkSaved() = saved <- true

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

    /// The reply tells the host that the window has room for more output (see `incoming`).
    member private this.OnOutput (gen: int) (n: OutputNotification) : Task =
        lock incoming (fun () ->
            incoming.Enqueue(struct (gen, n))
            incomingSize <- incomingSize + (if isNull n.text then 0 else n.text.Length)

            if not drainPosted then
                drainPosted <- true

                post (fun () ->
                    Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        Windows.Threading.DispatcherPriority.Background,
                        Action(fun () -> try drainOutput () with e -> Log.exn "output" e)
                    )
                    |> ignore)

            if incomingSize > incomingLimit then
                if isNull incomingRoom then
                    incomingRoom <- TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously)

                incomingRoom.Task :> Task
            else
                Task.CompletedTask)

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
            // The process is gone, but the connection still has its JSON-RPC object.
            dropConnection ()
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

        let watch = Diagnostics.Stopwatch.StartNew()

        let connect (args: string[]) : Task<Connection> =
            let fresh () = HostConnection.start args directory (this.OnOutput gen) (this.OnReadLine gen)

            match spare with
            | Some(spareArgs, spareDirectory, starting, owner) when spareArgs = args && not starting.IsFaulted && not starting.IsCanceled ->
                spare <- None
                owner.Value <- (this, gen)
                Log.write "start: the spare session"

                pendingDirectory <-
                    if String.Equals(spareDirectory, directory, StringComparison.OrdinalIgnoreCase) then null else directory

                task {
                    try
                        let! conn = starting

                        // pendingDirectory stays: a new process starts in `directory`, so the move
                        // does nothing, and a FollowSolution during the start is not lost.
                        if conn.Exited.IsCompleted then
                            return! fresh ()
                        else
                            return conn
                    with _ ->
                        return! fresh ()
                }
            | Some _ when String.IsNullOrWhiteSpace options ->
                // The default arguments changed (the settings, or the language of the folder's
                // SDK): the spare is of no use.
                killSpare ()
                fresh ()
            | _ -> fresh ()

        let baseArgs = arguments ()

        task {
            try
                // Known at once for a folder that was seen before (HostConnection.sdkLanguage).
                let! sdk = HostConnection.sdkLanguage directory
                let choice = SdkLanguage.choose baseArgs (HostConnection.hostLanguage ()) sdk
                let args = Array.append baseArgs choice.Arguments

                // A Reset during the first look-up of a folder: the newer start takes the spare.
                let! conn = if gen = generation then connect args else Task.FromResult(Unchecked.defaultof<Connection>)

                if isNull (box conn) then
                    ()
                elif gen <> generation then
                    conn.Kill()
                else
                    connection <- Some conn
                    this.SendPrintWidth()

                    conn.Exited.ContinueWith(fun (t: Task<int>) -> post (fun () -> this.OnExited gen t.Result conn.StandardError))
                    |> ignore

                    let! init = conn.Initialize()

                    if gen = generation then
                        // The language that the session uses: the SDK's language when it is older.
                        info <- Some { init with languageVersion = choice.Language |> Option.defaultValue init.languageVersion }
                        languageNote <- choice.Note
                        workingDirectory <- (if isNull pendingDirectory then init.workingDirectory else pendingDirectory)
                        let debugNote = if debuggable then " · debugging on" else ""
                        // The time from the start (or the Reset) to here: with a spare, the process started earlier.
                        let startup = Logic.Echo.elapsed (float watch.ElapsedMilliseconds)
                        let language = choice.Note |> Option.defaultValue $"F# {init.languageVersion}"
                        notice Info $"Session started · {init.runtime} · {language} · {startup}{debugNote}" ""

                        // Once for each window: the next Reset has the same SDK.
                        match choice.Warning with
                        | Some(text, detail) when text <> sdkWarning ->
                            sdkWarning <- text
                            notice Warning text detail
                        | _ -> ()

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
                    dropConnection ()
                    match (match e with :? AggregateException as a -> a.InnerException | e -> e) with
                    | :? HostStartException as failed when failed.Missing.IsSome ->
                        let missing = failed.Missing.Value

                        let link =
                            {
                                Text = "Download"
                                Tip = missing.Download
                                Run = fun () -> Process.Start(ProcessStartInfo(missing.Download, UseShellExecute = true)) |> ignore
                            }

                        // The text of dotnet.exe stays in the details: it lists the runtimes that are installed.
                        noticeAdded.Trigger { Kind = Error; Text = "F# Interactive did not start. " + missing.Text; Detail = failed.Message; Link = Some link }
                    | inner -> notice Error "F# Interactive did not start." inner.Message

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
                        colors = null
                    }

            match Submission.localDirective cell.Code with
            | Some Submission.Quit ->
                cell.Output.Write("The session ended.", false)
                finish cell Succeeded
                generation <- generation + 1
                dropConnection ()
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
            cell.Generation <- gen
            lastRunGeneration <- gen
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
                        // A folder that waits for the next code from the input box is where that code runs.
                        workingDirectory <- (if isNull pendingDirectory then result.workingDirectory else pendingDirectory)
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
    /// Only a session with the default arguments makes one: the spare is for all the sessions.
    member private this.PrepareSpare(args: string[], directory: string) =
        if Settings.current.FastReset && spare.IsNone && String.IsNullOrWhiteSpace options then
            let owner = ref (Unchecked.defaultof<SessionManager>, -1)

            let output n =
                match owner.Value with
                | (m, g) when not (isNull (box m)) -> m.OnOutput g n
                | _ -> Task.CompletedTask

            let readLine () =
                match owner.Value with
                | (m, g) when not (isNull (box m)) -> m.OnReadLine g ()
                | _ -> Task.FromResult<string> null

            let starting = HostConnection.start args directory output readLine
            spare <- Some(args, directory, starting, owner)

    /// Starts the session if it is not running.
    member this.Start() =
        if state = Stopped then
            this.StartCore()

    /// A solution or a folder opened or closed: the session goes to its folder (InitialDirectory),
    /// and keeps its values. The process changes its folder with the next code from the input box,
    /// as for a spare; code from a script goes to the script's folder in any case. The host changes
    /// its folder only before a submission, so code that runs now keeps its folder.
    member this.FollowSolution() =
        let same (a: string) (b: string) =
            not (isNull a) && not (isNull b)
            && String.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)

        match (try this.InitialDirectory.Invoke() with _ -> null) with
        | null -> ()
        | directory when same directory workingDirectory -> ()
        | directory ->
            workingDirectory <- directory

            // The next start in this folder then does not wait for `dotnet`.
            HostConnection.sdkLanguage directory |> ignore

            // Starting: the process can be a spare in another folder, and Initialize must not show
            // the folder where the process started.
            if state <> Stopped then
                pendingDirectory <- directory

            stateChanged.Trigger state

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
                // The cells run again here: no link to run them again.
                this.Reset(runAgain = false)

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

    /// A new batch: the cells that have it stop running when one of them fails or is stopped.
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

    /// What a reset removes: the number of cells that ran without errors in this session
    /// process, and their run time in milliseconds.
    member this.ResetLoss: int * float =
        let lost: Cell[] = this.CellsWithValues()
        lost.Length, lost |> Array.sumBy _.ElapsedMilliseconds

    /// The cell ran in this session process, so its value handles are for this process. Each process
    /// starts its handles at 1 again: in another one, the same handle is another value.
    member _.HasValuesOf(cell: Cell) =
        connection.IsSome && not cell.Restored && cell.Generation = generation

    /// The cells whose values are in this session process: they ran without errors in it.
    member private this.CellsWithValues() : Cell[] =
        cells
        |> Seq.filter (fun c ->
            c.State = Succeeded && this.HasValuesOf c
            && not (String.IsNullOrWhiteSpace c.Code) && (Submission.localDirective c.Code).IsNone)
        |> Array.ofSeq

    /// Runs again, in order, the cells that a reset removed the values of. In notebook mode they
    /// run in their places. They stop at the first cell that fails.
    member private this.RunAgain(lost: Cell[], origin: Cell -> Origin) =
        batch <- batch + 1

        for c in lost do
            let fresh =
                if notebook then
                    if cells.Contains c then this.RunInPlace(c, c.Code, origin c) else null
                else
                    this.Execute(c.Code, origin c, false)

            if not (isNull fresh) then
                fresh.Batch <- batch

    /// Gives a cell's link to its source for a new run (see RunAgain). Set by the window.
    member val OriginForRun: Func<Cell, Origin> = Func<Cell, Origin>(fun c -> c.Origin) with get, set

    /// Ends the process and starts a new one. With `debug`, the new one is debuggable whatever
    /// the options say. With `runAgain` (the default), the notice has a link that runs again
    /// the cells whose values the reset removed.
    member this.Reset(?debug: bool, ?runAgain: bool) =
        let lost = if defaultArg runAgain true then this.CellsWithValues() else [||]
        forceDebug <- defaultArg debug forceDebug
        generation <- generation + 1

        dropConnection ()

        if not (isNull running) then
            let cell = running
            running <- null
            cell.Output.Write("The session was reset.", true)
            finish cell Cancelled

        cancelQueued "The session was reset before this code ran."

        if lost.Length = 0 then
            notice Info "Session reset." ""
        else
            let mutable used = false
            let what = if lost.Length = 1 then "the cell" else $"the {lost.Length} cells"

            let link =
                { Text = $"Run {what} again ({Echo.elapsed (lost |> Array.sumBy _.ElapsedMilliseconds)})"
                  Tip = "Run again, in order, the cells whose values the reset removed. They stop at the first cell that fails."
                  Run =
                    fun () ->
                        // One time only: a second click would run the cells a second time.
                        if not used then
                            used <- true
                            this.RunAgain(lost, this.OriginForRun.Invoke) }

            noticeAdded.Trigger { Kind = Info; Text = "Session reset."; Detail = ""; Link = Some link }

        this.StartCore()
        restartNumbers ()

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

    /// Removes finished cells from the transcript. After a reset, with no cell run since, the
    /// numbers start at 1 again.
    member _.Clear() =
        cells.RemoveAll(fun c -> c.State.IsFinished) |> ignore
        restartNumbers ()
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
    /// that succeeded. They stop at the first cell that fails or that the user stops. `origin` gives a
    /// cell's link to its source, or null when the source changed.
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
        let batch = this.NewBatch()

        for code, o in again do
            let fresh = this.Execute(code, o, false)

            if not (isNull fresh) then
                fresh.Batch <- batch

    member _.Shutdown() =
        generation <- generation + 1

        dropConnection ()

        // The code that waits for the session (a debugger attach, a temporary breakpoint) must
        // see that it ended.
        if not (isNull running) then
            let cell = running
            running <- null
            finish cell Cancelled

        cancelQueued "The session ended before this code ran."
        setState Stopped

/// The sessions: one for each F# Interactive window, with the instance number of the window as
/// its id. Session 0 always exists. A script runs in the session where it ran first.
module Sessions =
    let private all = List<SessionManager>()
    let private scripts = Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    let private changed = Event<unit>()
    let mutable private factory: int -> SessionManager = fun _ -> null

    /// A session was added, removed or renamed, or a script went to another session.
    let Changed = changed.Publish

    /// Called by the package: makes a new session with an id.
    let initialize (create: int -> SessionManager) = factory <- create

    let private afterOpen = List<unit -> unit>()
    let mutable private opening = false

    /// Called by the package when a solution or a folder starts to open, also at the start of
    /// Visual Studio, where the windows come before the solution. Without the wait, a window showed
    /// the transcript of the old place, and a new session started in the old folder.
    let waitForOpen () = opening <- true

    /// Work waits for a solution or a folder that opens.
    let waiting () = opening

    /// Runs the action now, or after the solution or the folder that opens.
    let whenOpen (action: unit -> unit) =
        if opening then afterOpen.Add action else action ()

    /// The solution or the folder is open, or its open stopped: the actions that wait run.
    let opened () =
        if opening then
            opening <- false
            let actions = List.ofSeq afterOpen
            afterOpen.Clear()

            for action in actions do
                try
                    action ()
                with e ->
                    Log.exn "after open" e

    let list () = all |> Seq.sortBy _.Id |> List.ofSeq

    let count () = all.Count

    let tryGet (id: int) = all |> Seq.tryFind (fun s -> s.Id = id)

    /// The session whose transcript has the cell. None after Clear, Delete, a run in place or the
    /// close of its session removed the cell.
    let ofCell (cell: Cell) =
        all |> Seq.tryFind (fun s -> s.Cells |> Seq.exists (fun c -> obj.ReferenceEquals(c, cell)))

    /// The session with the id; makes it when it does not exist. Null before the package starts.
    let get (id: int) =
        match tryGet id with
        | Some s -> s
        | None ->
            match factory id with
            | null -> null
            | s ->
                all.Add s
                s.NameChanged.Add(fun () -> changed.Trigger())
                changed.Trigger()
                s

    /// The session of the window that had the focus last; else session 0. Null before the package starts.
    let active () =
        match SessionManager.Instance with
        | null -> (match tryGet 0 with Some s -> s | None -> null)
        | s when all.Contains s -> s
        | _ -> (match tryGet 0 with Some s -> s | None -> null)

    let activate (session: SessionManager) =
        if not (isNull session) && not (obj.ReferenceEquals(SessionManager.Instance, session)) then
            SessionManager.Instance <- session

    /// The lowest id that no session has.
    let nextId () = Seq.initInfinite id |> Seq.find (fun i -> (tryGet i).IsNone)

    /// The session of the script, if the script ran in a session that still exists.
    let ofScript (path: string) =
        if String.IsNullOrEmpty path then
            None
        else
            match scripts.TryGetValue path with
            | true, id -> tryGet id
            | _ -> None

    /// The session for code from a file: the session of the script, else the active session.
    let forScript (path: string) =
        match ofScript path with
        | Some s -> s
        | None -> active ()

    /// The script runs in the session from now on.
    let assign (path: string) (session: SessionManager) =
        if not (String.IsNullOrEmpty path) && not (isNull session) then
            match scripts.TryGetValue path with
            | true, id when id = session.Id -> ()
            | _ ->
                scripts[path] <- session.Id
                changed.Trigger()

    /// The scripts and the ids of their sessions (to save them).
    let scriptSessions () = [ for KeyValue(path, id) in scripts -> path, id ]

    /// Replaces the scripts and their sessions (a solution opens).
    let setScriptSessions (pairs: (string * int) list) =
        scripts.Clear()

        for path, id in pairs do
            scripts[path] <- id

        changed.Trigger()

    /// Ends the session and forgets it. Session 0 stays.
    let remove (session: SessionManager) =
        if not (isNull session) && session.Id <> 0 && all.Remove session then
            session.Shutdown()

            for path in [ for KeyValue(p, id) in scripts do if id = session.Id then p ] do
                scripts.Remove path |> ignore

            if obj.ReferenceEquals(SessionManager.Instance, session) then
                SessionManager.Instance <- (match tryGet 0 with Some s -> s | None -> null)

            changed.Trigger()
