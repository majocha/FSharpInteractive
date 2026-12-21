/// The cells of a session and the order in which they run: the run numbers, the queue, the runs of
/// more than one cell, and which session process has the values of a cell. It knows no process, no
/// thread and no window, so the Logic tests cover its rules. `SessionManager` starts the process,
/// sends the code and shows the notices.
namespace FSharp.Interactive

open System
open System.Collections.Generic

open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic

/// What a session does next.
[<RequireQualifiedAccess>]
type NextCell =
    | Nothing
    /// #clear or #quit: the window does it, and the host gets no code.
    | Directive of Cell * Submission.LocalDirective
    | Code of Cell

/// `maxOutputLines` is asked for each new cell, because it is a setting. `handlerFailed` gets the
/// name and the exception of an event handler that throws.
[<Sealed>]
type SessionCells(maxOutputLines: unit -> int, handlerFailed: string -> exn -> unit) =
    let cells = List<Cell>()
    let queue = Queue<Cell>()
    let mutable running: Cell = null
    let mutable generation = 0
    let mutable number = 0
    let mutable batch = 0
    // The generation of the last cell that a session process took (0: none).
    let mutable lastRunGeneration = 0

    let added = Event<Cell>()
    let completed = Event<Cell>()
    let replaced = Event<Cell * Cell>()
    let removed = Event<Cell>()
    let moved = Event<Cell * Cell * bool>()
    let cleared = Event<unit>()
    let changed = Event<unit>()

    /// The result of a cell that the host did not run to its end.
    let resultWithoutHost (success: bool) (error: ErrorInfo) (elapsed: float) (workingDirectory: string) : ExecuteResult =
        {
            success = success
            cancelled = false
            diagnostics = [||]
            error = error
            echo = ""
            values = [||]
            elapsedMilliseconds = elapsed
            workingDirectory = workingDirectory
            outputSequence = 0L
            colors = null
        }

    /// Code for the host, not an empty cell and not #clear or #quit.
    let hasCode (cell: Cell) =
        not (String.IsNullOrWhiteSpace cell.Code) && (Submission.localDirective cell.Code).IsNone

    // A handler that throws must not stop the session: it would stay busy.
    let safely (name: string) (f: unit -> unit) =
        try
            f ()
        with e ->
            handlerFailed name e

    let newCell (code: string) (origin: Origin) (debug: bool) (cellBatch: int) =
        number <- number + 1
        Cell(number, code, origin, debug, maxOutputLines (), Batch = cellBatch)

    let add (code: string) (origin: Origin) (debug: bool) (cellBatch: int) =
        let cell = newCell code origin debug cellBatch
        cells.Add cell
        queue.Enqueue cell
        added.Trigger cell
        cell

    let replace (cell: Cell) (code: string) (origin: Origin) (cellBatch: int) : Cell =
        match cells.IndexOf cell with
        | i when i >= 0 && cell.State.IsFinished ->
            let fresh = newCell code origin false cellBatch
            cells[i] <- fresh
            queue.Enqueue fresh
            replaced.Trigger((cell, fresh))
            fresh
        | _ -> null

    let newBatch () =
        batch <- batch + 1
        batch

    let rec finish (cell: Cell) (state: CellState) =
        cell.Output.Flush()
        cell.State <- state

        if not (isNull cell.Input) then
            cell.Input.TrySetResult null |> ignore
            cell.Input <- null

        safely "changed" cell.NotifyChanged
        safely "completed" (fun () -> completed.Trigger cell)
        safely "transcript" changed.Trigger

        // Run to here ends at the first cell that fails or that the user stops, as in a notebook.
        match Notebook.whyRunEnds (state = Failed) cell.InterruptRequested with
        | Some reason when cell.Batch > 0 -> cancelWaiting reason (fun c -> c.Batch = cell.Batch)
        | _ -> ()

    /// Cancels the cells of the queue that `choose` accepts. The others keep their order.
    and cancelWaiting (reason: string) (choose: Cell -> bool) =
        let chosen, others = queue.ToArray() |> Array.partition choose
        queue.Clear()

        for c in others do
            queue.Enqueue c

        for c in chosen do
            c.Output.Write(reason, true)
            finish c Cancelled

    let endRunning (complete: Cell -> unit) =
        match running with
        | null -> ()
        | cell ->
            running <- null
            complete cell

    let fail (error: ErrorInfo) (workingDirectory: string) (cell: Cell) =
        cell.Result <- Some(resultWithoutHost false error cell.ElapsedMilliseconds workingDirectory)
        finish cell Failed

    /// A new cell that waits in the queue.
    member _.Added = added.Publish

    /// A cell finished: succeeded, failed or cancelled.
    member _.Completed = completed.Publish

    /// A new cell took the place of a finished one. (the old cell, the new one)
    member _.Replaced = replaced.Publish

    member _.Removed = removed.Publish

    /// A cell changed places with its neighbor. (the cell, the neighbor, it went down)
    member _.Moved = moved.Publish

    /// Many cells came or went: draw all of them again.
    member _.Cleared = cleared.Publish

    /// Cells finished, moved or went: time to save the transcript.
    member _.Changed = changed.Publish

    member _.All: IReadOnlyList<Cell> = cells

    /// The cell whose code the session process runs, or null.
    member _.Running = running

    member _.HasWaiting = queue.Count > 0

    /// Changes each time the session process ends or is replaced: what it loaded is gone.
    member _.Generation = generation

    /// The session process ends or a new one starts.
    member _.NextGeneration() =
        generation <- generation + 1
        generation

    /// A new batch: the cells that have it stop running when one of them fails or is stopped.
    member _.NewBatch() = newBatch ()

    /// A new cell at the end, in the queue.
    member _.Add(code: string, origin: Origin, debug: bool) : Cell = add code origin debug 0

    /// A new cell with the next run number, in the place of a finished one and in the queue. Null
    /// when the cell is not in the transcript or has not finished.
    member _.Replace(cell: Cell, code: string, origin: Origin) : Cell = replace cell code origin 0

    /// Queues the finished cells from the first one to `cell`, in their places, as one batch.
    /// `origin` gives a cell's link to its source (null when the source changed).
    member _.ReplaceTo(cell: Cell, origin: Cell -> Origin) =
        let targets =
            cells.GetRange(0, cells.IndexOf cell + 1)
            |> Seq.filter (fun c -> hasCode c && c.State.IsFinished)
            |> List.ofSeq

        let batch = newBatch ()

        for c in targets do
            replace c c.Code (origin c) batch |> ignore

    /// Queues the code of these cells again, as one batch: in their places, without the cells that
    /// are not in the transcript now, or as new cells at the end.
    member _.AddAgain(again: Cell[], inPlace: bool, origin: Cell -> Origin) =
        let batch = newBatch ()

        for c in again do
            if inPlace then
                replace c c.Code (origin c) batch |> ignore
            else
                add c.Code (origin c) false batch |> ignore

    /// Queues the cells of the saved transcript again, as one batch: those that succeeded. With
    /// `inPlace`, all of them that finished, in their places. Else new cells take the place of all.
    member this.AddRestoredAgain(inPlace: bool, origin: Cell -> Origin) =
        if inPlace then
            match cells |> Seq.filter _.Restored |> Seq.tryLast with
            | Some last -> this.ReplaceTo(last, origin)
            | None -> ()
        else
            // The origins come first: they can need the cells in the transcript.
            let again =
                [| for c in cells do
                       if c.Restored && c.State = Succeeded && hasCode c then
                           c, origin c |]

            this.RemoveRestored()
            let batch = newBatch ()

            for c, o in again do
                add c.Code o false batch |> ignore

    /// Takes the next cell from the queue, for the session process that is ready. Code is then the
    /// running cell. A directive is not: `CompleteDirective` finishes it.
    member _.Take() : NextCell =
        if not (isNull running) || queue.Count = 0 then
            NextCell.Nothing
        else
            let cell = queue.Dequeue()
            cell.Started <- DateTime.Now

            match Submission.localDirective cell.Code with
            | Some directive -> NextCell.Directive(cell, directive)
            | None ->
                running <- cell
                cell.Generation <- generation
                lastRunGeneration <- generation
                cell.State <- Running
                NextCell.Code cell

    /// The cell still runs in the process of `gen`. A reply for another cell comes from a process
    /// that a reset ended: it must change nothing.
    member _.IsRunning(gen: int, cell: Cell) =
        gen = generation && not (isNull cell) && obj.ReferenceEquals(running, cell)

    /// The running cell got its result.
    member _.Complete(result: ExecuteResult) =
        endRunning (fun cell ->
            cell.Result <- Some result
            finish cell (if result.success then Succeeded elif result.cancelled then Cancelled else Failed))

    member _.CompleteDirective(cell: Cell, text: string, workingDirectory: string) =
        cell.Result <- Some(resultWithoutHost true Unchecked.defaultof<_> 0.0 workingDirectory)
        cell.Output.Write(text, false)
        finish cell Succeeded

    /// The running cell got no result: the connection failed, or the process ended.
    member _.FailRunning(error: ErrorInfo, workingDirectory: string) =
        endRunning (fail error workingDirectory)

    /// The session process ended while the cell ran. `text` can be empty.
    member _.CancelRunning(text: string) =
        endRunning (fun cell ->
            cell.Output.Write(text, true)
            finish cell Cancelled)

    /// The cells that wait do not run.
    member _.CancelWaiting(reason: string) = cancelWaiting reason (fun _ -> true)

    /// The cell for output: the running cell. Output of no running cell (a background thread, a
    /// timer) goes to the newest cell.
    member _.OutputTarget() : Cell =
        if not (isNull running) then
            running
        elif cells.Count > 0 then
            cells[cells.Count - 1]
        else
            let cell = newCell "" null false 0
            cell.State <- Succeeded
            cells.Add cell
            added.Trigger cell
            cell

    /// The cell ran in the session process of now, so its value handles are for this process. Each
    /// process starts its handles at 1 again: in another one, the same handle is another value.
    member _.IsFromThisProcess(cell: Cell) =
        not cell.Restored && cell.Generation = generation

    /// The cells that a reset removes the values of: they ran without errors in the process of now.
    member this.WithValues() : Cell[] =
        [| for c in cells do
               if c.State = Succeeded && this.IsFromThisProcess c && hasCode c then
                   c |]

    /// Numbers start at 1 again when the transcript is empty and no cell ran in this session
    /// process. The process then has no values from the old numbers. In notebook mode, the
    /// cell bar ignores the runs of an earlier process, so the old numbers do not clash with
    /// the new ones.
    member _.RestartNumbers() =
        if cells.Count = 0 && lastRunGeneration <> generation then
            number <- 0

    /// Removes a finished cell from the transcript.
    member _.Delete(cell: Cell) =
        if cell.State.IsFinished && cells.Remove cell then
            removed.Trigger cell
            changed.Trigger()

    /// Moves a cell one place up (-1) or down (1).
    member _.Move(cell: Cell, delta: int) =
        let i = cells.IndexOf cell
        let j = i + delta

        if i >= 0 && j >= 0 && j < cells.Count then
            let other = cells[j]
            cells[i] <- other
            cells[j] <- cell
            moved.Trigger((cell, other, delta > 0))
            changed.Trigger()

    /// Removes the finished cells. After a reset, with no cell run since, the numbers start at 1
    /// again.
    member this.Clear() =
        cells.RemoveAll(fun c -> c.State.IsFinished) |> ignore
        this.RestartNumbers()
        cleared.Trigger()
        changed.Trigger()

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
            changed.Trigger()
