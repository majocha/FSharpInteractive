/// Keeps the transcript between Visual Studio sessions: saves it to a file of the solution a moment
/// after each change, and loads it when the solution opens (Logic/Transcript.fs).
namespace FSharp.Interactive

open System
open System.Collections.Generic
open System.IO
open System.Threading.Tasks

open FSharp.Interactive.Logic
open FSharp.Interactive.Logic.Transcript

module TranscriptCells =
    let private stateName (state: CellState) =
        match state with
        | Succeeded -> "Succeeded"
        | Failed -> "Failed"
        | Cancelled -> "Cancelled"
        | Queued
        | Running -> null

    /// A copy of a finished cell to save; None for a cell that has not finished.
    let toSaved (cell: Cell) : SavedCell option =
        match stateName cell.State with
        | null -> None
        | state ->
            Some
                {
                    number = cell.Number
                    code = cell.Code
                    path = (match cell.Origin with null -> null | o -> o.Path)
                    firstLine = (match cell.Origin with null -> 0 | o -> o.FirstLine)
                    lastLine = (match cell.Origin with null -> 0 | o -> o.LastLine)
                    state = state
                    started = cell.Started
                    output = cell.Output.Chunks Transcript.maxOutputLines |> Array.map (fun struct (text, error) -> { text = text; error = error })
                    result = (match cell.Result with Some r -> r | None -> Unchecked.defaultof<_>)
                    // Copies: the file is written on another thread.
                    children = Dictionary(cell.Children)
                    tables = Dictionary(cell.Tables)
                    charts = Dictionary(cell.Charts)
                    images =
                        let kept = Dictionary<int, FSharp.Interactive.Protocol.ImageResult>()

                        for KeyValue(k, v) in cell.Images do
                            if not (isNull v.data) && v.data.Length <= Transcript.maxImageBytes then
                                kept[k] <- v

                        kept
                }

    let private copyInto (target: Dictionary<int, 'T>) (source: Dictionary<int, 'T>) =
        if not (isNull source) then
            for KeyValue(k, v) in source do
                target[k] <- v

    let ofSaved (saved: SavedCell) : Cell =
        let origin =
            if String.IsNullOrEmpty saved.path then null else Origin(saved.path, saved.firstLine, saved.lastLine)

        let cell = Cell(saved.number, (if isNull saved.code then "" else saved.code), origin, false, Settings.current.MaxOutputLines)

        if not (isNull saved.output) then
            for o in saved.output do
                cell.Output.Write(o.text, o.error)

        cell.Output.Flush()
        cell.Result <- if isNull (box saved.result) then None else Some saved.result

        cell.State <-
            match saved.state with
            | "Failed" -> Failed
            | "Cancelled" -> Cancelled
            | _ -> Succeeded

        cell.Started <- saved.started
        copyInto cell.Children saved.children
        copyInto cell.Tables saved.tables
        copyInto cell.Charts saved.charts
        copyInto cell.Images saved.images
        cell

    /// The cell's link to its source when the file still has the code there; else null (the code
    /// runs without a link, and without wrong debugging information).
    let currentOrigin (cell: Cell) : Origin =
        match cell.Origin with
        | null -> null
        | o ->
            try
                if File.Exists o.Path && Transcript.originMatches (File.ReadAllText o.Path) o.FirstLine o.LastLine cell.Code then
                    Origin(o.Path, o.FirstLine, o.LastLine)
                else
                    null
            with _ ->
                null

/// Saves and loads the transcript of a session, with its name, options and scripts. Each session
/// has its file (Transcript.fileForSession). `solution` gives the solution file, and in Open
/// Folder mode the folder (null when there is none). Members are called on the UI thread.
[<Sealed; AllowNullLiteral>]
type TranscriptStore(session: SessionManager, solution: unit -> string * string) =
    static let stores = List<TranscriptStore>()
    static let processId = Diagnostics.Process.GetCurrentProcess().Id
    let writeLock = obj ()
    let mutable path: string = null
    let mutable scheduled = false
    let mutable restoredFrom = DateTime.MinValue
    let mutable forgotten = false
    let mutable loaded = false
    // Each snapshot has a number, and a file gets only a newer snapshot than the one it has. A
    // write on another thread can wait for the lock after a later SaveNow.
    let mutable snapshots = 0
    let written = Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)

    let enabled () = Settings.current.KeepTranscript

    let fileNow () =
        let file, folder = solution ()
        Transcript.fileForSession file folder Log.dataFolder session.Id

    /// The transcript now, with the next snapshot number.
    let snapshot () =
        let cells = session.Cells |> Seq.choose TranscriptCells.toSaved |> Array.ofSeq
        let scripts = [| for p, id in Sessions.scriptSessions () do if id = session.Id then p |]
        snapshots <- snapshots + 1

        struct (snapshots,
                {
                    version = Transcript.currentVersion
                    saved = DateTime.Now
                    cells = cells
                    notebook = session.Notebook
                    name = (if session.Name = session.DefaultName then null else session.Name)
                    options = (if String.IsNullOrEmpty session.Options then null else session.Options)
                    scripts = (if scripts.Length = 0 then null else scripts)
                })

    let writeFile (file: string) (transcript: SavedTranscript) =
        try
            // An empty notebook is kept: its mode is. So are a name, options and scripts.
            if transcript.cells.Length = 0 && not transcript.notebook && isNull transcript.name
               && isNull transcript.options && isNull transcript.scripts then
                if File.Exists file then File.Delete file
            else
                Directory.CreateDirectory(Path.GetDirectoryName file) |> ignore
                // Two Visual Studio processes can save the same file (without a solution, the file
                // is in the data folder): each one writes its own temporary file.
                let temporary = $"{file}.{processId}.tmp"
                File.WriteAllText(temporary, Transcript.serialize transcript)

                if File.Exists file then File.Replace(temporary, file, null)
                else File.Move(temporary, file)
        with e ->
            Log.exn "save transcript" e

    /// Writes a snapshot, unless the file has a newer one. After Forget, the file stays deleted.
    let write (file: string) (struct (number: int, transcript: SavedTranscript)) =
        lock writeLock (fun () ->
            let newer =
                match written.TryGetValue file with
                | true, n -> number > n
                | _ -> true

            if newer && not forgotten then
                written[file] <- number
                writeFile file transcript)

    /// The store of the session; null when it has none.
    static member For(session: SessionManager) =
        stores |> Seq.tryFind (fun s -> obj.ReferenceEquals(s.Session, session)) |> Option.toObj

    member _.Session = session

    member _.Loaded = loaded

    /// When the restored cells were saved.
    member _.RestoredFrom = restoredFrom

    /// Writes the transcript now, on this thread (Visual Studio closes, the solution changes).
    member _.SaveNow() =
        if enabled () && not (isNull path) && not forgotten then
            write path (snapshot ())

    /// Writes the transcript a moment from now, on another thread.
    member this.ScheduleSave() =
        if enabled () && not scheduled && not forgotten then
            scheduled <- true

            Task
                .Delay(1500)
                .ContinueWith(
                    (fun (_: Task) ->
                        scheduled <- false

                        if not (isNull path) && not forgotten then
                            let file = path
                            let transcript = snapshot ()
                            Task.Run(fun () -> write file transcript) |> ignore),
                    TaskScheduler.FromCurrentSynchronizationContext()
                )
            |> ignore

    /// The session ended: deletes its file, so that a new session with its id starts empty.
    member this.Forget() =
        forgotten <- true
        stores.Remove this |> ignore

        if not (isNull path) then
            lock writeLock (fun () -> try File.Delete path with e -> Log.exn "delete transcript" e)

    member _.Load() =
        loaded <- true

        if enabled () then
            if isNull path then
                path <- fileNow ()

            try
                // The mode belongs to the transcript of the solution.
                let mutable notebook = false
                session.Name <- session.DefaultName
                session.Options <- ""

                if File.Exists path then
                    match Transcript.deserialize (File.ReadAllText path) with
                    | Some t ->
                        restoredFrom <- t.saved
                        notebook <- t.notebook
                        session.Name <- (if isNull t.name then session.DefaultName else t.name)
                        session.Options <- t.options

                        if not (isNull t.scripts) then
                            for script in t.scripts do
                                Sessions.assign script session

                        session.AddRestored [ for c in t.cells -> TranscriptCells.ofSaved c ]
                    | None -> Log.write ("not a transcript: " + path)

                session.Notebook <- notebook
            with e ->
                Log.exn "load transcript" e

    /// Saves all the transcripts (Visual Studio closes, the solution closes).
    static member SaveAll() =
        for store in List.ofSeq stores do
            store.SaveNow()

    /// Saves the transcripts of the solution that closes, and shows the ones of the solution that
    /// is open now (none: the transcripts of no solution).
    static member SolutionChanged() =
        TranscriptStore.SaveAll()
        Sessions.setScriptSessions []

        for store in List.ofSeq stores do
            store.Reload()

    /// A solution or a folder starts to open: saves the transcripts, and takes them from the
    /// windows until it is open (SolutionChanged). A cell that runs stays.
    static member UnloadAll() =
        TranscriptStore.SaveAll()

        for store in List.ofSeq stores do
            store.Unload()

    member private this.Unload() =
        path <- null
        loaded <- false
        session.Clear()

    member private this.Reload() =
        path <- fileNow ()

        // After UnloadAll, the cells are the ones that ran during the open: they stay, after the
        // restored cells, and go to the file of the new place.
        if loaded then
            session.Clear()

        this.Load()

    /// Starts to keep the transcript of the session: loads the saved one and saves on each change.
    static member Start(session: SessionManager, solution: unit -> string * string) =
        let store = TranscriptStore(session, solution)
        stores.Add store
        session.TranscriptChanged.Add(fun () -> store.ScheduleSave())
        // The solution that opens can have loaded the transcript already (SolutionChanged).
        Sessions.whenOpen (fun () -> if not store.Loaded then store.Load())
        store

    /// A session was renamed or a script went to another session: the files say so.
    static member SessionsChanged() =
        for store in List.ofSeq stores do
            store.ScheduleSave()
