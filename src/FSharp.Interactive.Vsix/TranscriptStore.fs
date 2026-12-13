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

/// Saves and loads the transcript of the session. Members are called on the UI thread.
[<Sealed; AllowNullLiteral>]
type TranscriptStore(session: SessionManager, solutionFile: unit -> string) =
    static let mutable instance: TranscriptStore = null
    let writeLock = obj ()
    let localAppData = Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData
    let mutable path: string = null
    let mutable scheduled = false
    let mutable restoredFrom = DateTime.MinValue

    let enabled () = Settings.current.KeepTranscript

    let snapshot () =
        let cells = session.Cells |> Seq.choose TranscriptCells.toSaved |> Array.ofSeq
        { version = Transcript.currentVersion; saved = DateTime.Now; cells = cells; notebook = session.Notebook }

    let write (file: string) (transcript: SavedTranscript) =
        lock writeLock (fun () ->
            try
                // An empty notebook is kept: its mode is.
                if transcript.cells.Length = 0 && not transcript.notebook then
                    if File.Exists file then File.Delete file
                else
                    Directory.CreateDirectory(Path.GetDirectoryName file) |> ignore
                    let temporary = file + ".tmp"
                    File.WriteAllText(temporary, Transcript.serialize transcript)

                    if File.Exists file then File.Replace(temporary, file, null)
                    else File.Move(temporary, file)
            with e ->
                Log.exn "save transcript" e)

    static member Instance = instance

    /// When the restored cells were saved.
    member _.RestoredFrom = restoredFrom

    /// Writes the transcript now, on this thread (Visual Studio closes, the solution changes).
    member _.SaveNow() =
        if enabled () && not (isNull path) then
            write path (snapshot ())

    /// Writes the transcript a moment from now, on another thread.
    member this.ScheduleSave() =
        if enabled () && not scheduled then
            scheduled <- true

            Task
                .Delay(1500)
                .ContinueWith(
                    (fun (_: Task) ->
                        scheduled <- false

                        if not (isNull path) then
                            let file = path
                            let transcript = snapshot ()
                            Task.Run(fun () -> write file transcript) |> ignore),
                    TaskScheduler.FromCurrentSynchronizationContext()
                )
            |> ignore

    /// Saves the transcript of the solution that closes, and shows the one of the solution that is
    /// open now (none: the transcript of no solution).
    member this.SolutionChanged() =
        this.SaveNow()
        path <- Transcript.fileFor (solutionFile ()) localAppData
        session.Clear()
        this.Load()

    member _.Load() =
        if enabled () then
            if isNull path then
                path <- Transcript.fileFor (solutionFile ()) localAppData

            try
                // The mode belongs to the transcript of the solution.
                let mutable notebook = false

                if File.Exists path then
                    match Transcript.deserialize (File.ReadAllText path) with
                    | Some t ->
                        restoredFrom <- t.saved
                        notebook <- t.notebook
                        session.AddRestored [ for c in t.cells -> TranscriptCells.ofSaved c ]
                    | None -> Log.write ("not a transcript: " + path)

                session.Notebook <- notebook
            with e ->
                Log.exn "load transcript" e

    /// Starts to keep the transcript: loads the saved one and saves on each change.
    static member Start(session: SessionManager, solutionFile: unit -> string) =
        let store = TranscriptStore(session, solutionFile)
        instance <- store
        session.TranscriptChanged.Add(fun () -> store.ScheduleSave())
        store.Load()
        store
