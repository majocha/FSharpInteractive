module FSharp.Interactive.Logic.Tests.SessionCellsTests

open System
open System.Threading.Tasks
open Xunit
open FSharp.Interactive
open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic

/// The cells of a session whose first process is ready.
let private started () =
    let cells = SessionCells((fun () -> 100), (fun name e -> failwith $"{name}: {e}"))
    cells.NextGeneration() |> ignore
    cells

let private add (cells: SessionCells) (code: string) = cells.Add(code, null, false)

let private result success cancelled : ExecuteResult =
    {
        success = success
        cancelled = cancelled
        diagnostics = [||]
        error = Unchecked.defaultof<_>
        echo = ""
        values = [||]
        elapsedMilliseconds = 5.0
        workingDirectory = "C:\\"
        outputSequence = 0L
        colors = null
    }

let private ok = result true false
let private failed = result false false

/// Takes the next cell, which must be code for the host.
let private take (cells: SessionCells) =
    match cells.Take() with
    | NextCell.Code cell -> cell
    | other -> failwith $"No code: {other}"

/// Runs all the cells that wait, and gives their code. `outcome` gives the result for a code.
let private runAll (outcome: string -> ExecuteResult) (cells: SessionCells) =
    [
        while cells.HasWaiting do
            let cell = take cells
            cell.Code
            cells.Complete(outcome cell.Code)
    ]

let private succeed (cells: SessionCells) = runAll (fun _ -> ok) cells |> ignore

let private codes (cells: SessionCells) = [ for c in cells.All -> c.Code ]
let private numbers (cells: SessionCells) = [ for c in cells.All -> c.Number ]
let private states (cells: SessionCells) = [ for c in cells.All -> c.State ]
let private output (cell: Cell) = cell.Output.PlainText.Trim()
let private noOrigin (_: Cell) : Origin = null

let private restored number code state = Cell(number, code, null, false, 100, State = state)

[<Fact>]
let ``cells run one at a time, in order`` () =
    let cells = started ()
    let a = add cells "a"
    let b = add cells "b"

    Assert.Same(a, take cells)
    Assert.Same(a, cells.Running)
    Assert.Equal(Running, a.State)
    Assert.Equal(NextCell.Nothing, cells.Take())
    Assert.Equal(Queued, b.State)

    cells.Complete ok
    Assert.Null cells.Running
    Assert.Equal(Succeeded, a.State)
    Assert.Same(b, take cells)
    Assert.Equal<int list>([ 1; 2 ], numbers cells)

[<Fact>]
let ``the result gives the state of the cell`` () =
    let cells = started ()

    for r in [ ok; failed; result false true ] do
        add cells "x" |> ignore
        take cells |> ignore
        cells.Complete r

    Assert.Equal<CellState list>([ Succeeded; Failed; Cancelled ], states cells)

[<Fact>]
let ``a directive is not code for the host`` () =
    let cells = started ()
    let clear = add cells "#clear"

    match cells.Take() with
    | NextCell.Directive(cell, Submission.Clear) -> Assert.Same(clear, cell)
    | other -> failwith $"{other}"

    Assert.Null cells.Running
    cells.CompleteDirective(clear, "", "C:\\")
    Assert.Equal(Succeeded, clear.State)
    Assert.Empty(cells.WithValues())

[<Fact>]
let ``cells that were sent apart run after a failure`` () =
    let cells = started ()

    for code in [ "a"; "bad"; "c" ] do
        add cells code |> ignore

    Assert.Equal<string list>([ "a"; "bad"; "c" ], runAll (fun c -> if c = "bad" then failed else ok) cells)

[<Fact>]
let ``a batch ends at the first failure, and other code still runs`` () =
    let cells = started ()

    for code in [ "a"; "bad"; "c" ] do
        add cells code |> ignore

    succeed cells
    cells.ReplaceTo(cells.All[2], noOrigin)
    add cells "apart" |> ignore

    Assert.Equal<string list>([ "a"; "bad"; "apart" ], runAll (fun c -> if c = "bad" then failed else ok) cells)
    Assert.Equal<CellState list>([ Succeeded; Failed; Cancelled; Succeeded ], states cells)
    Assert.Equal("Not run: a cell above failed.", output cells.All[2])
    Assert.False cells.All[2].WasStarted

[<Fact>]
let ``Stop ends the batch, also when the code still succeeded`` () =
    let cells = started ()

    for code in [ "a"; "b" ] do
        add cells code |> ignore

    succeed cells
    cells.ReplaceTo(cells.All[1], noOrigin)
    (take cells).InterruptRequested <- true
    cells.Complete ok

    Assert.False cells.HasWaiting
    Assert.Equal<CellState list>([ Succeeded; Cancelled ], states cells)
    Assert.Equal("Not run: the run was stopped.", output cells.All[1])

[<Fact>]
let ``a failure in one batch does not end another batch`` () =
    let cells = started ()
    add cells "a" |> ignore
    add cells "b" |> ignore
    succeed cells
    let first = Array.ofSeq cells.All
    cells.AddAgain(first, false, noOrigin)
    cells.AddAgain(first, false, noOrigin)
    let mutable runs = 0

    let outcome _ =
        runs <- runs + 1
        if runs = 1 then failed else ok

    Assert.Equal<string list>([ "a"; "a"; "b" ], runAll outcome cells)

[<Fact>]
let ``a cell runs again in its place with the next number`` () =
    let cells = started ()

    for code in [ "a"; "b"; "c" ] do
        add cells code |> ignore

    succeed cells
    let old = cells.All[1]
    let fresh = cells.Replace(old, "b2", null)

    Assert.Equal<string list>([ "a"; "b2"; "c" ], codes cells)
    Assert.Equal(4, fresh.Number)
    // It waits now, and the old one is gone: neither can run again in place.
    Assert.Null(cells.Replace(fresh, "b3", null))
    Assert.Null(cells.Replace(old, "b3", null))
    Assert.Equal<string list>([ "b2" ], runAll (fun _ -> ok) cells)

[<Fact>]
let ``Run to here takes the finished code to the cell, without directives`` () =
    let cells = started ()

    let finish (cell: Cell) =
        match cells.Take() with
        | NextCell.Directive(c, _) -> cells.CompleteDirective(c, "", "C:\\")
        | _ -> cells.Complete ok

    for code in [ "a"; "#clear"; " "; "b"; "c" ] do
        add cells code |> finish

    cells.ReplaceTo(cells.All[3], noOrigin)
    Assert.Equal<string list>([ "a"; "b" ], runAll (fun _ -> ok) cells)

    // A cell that is not in the transcript: nothing runs.
    cells.ReplaceTo(restored 1 "x" Succeeded, noOrigin)
    Assert.False cells.HasWaiting

[<Fact>]
let ``a reset cancels the running cell and the cells that wait`` () =
    let cells = started ()

    for code in [ "a"; "b"; "c" ] do
        add cells code |> ignore

    let gen = cells.Generation
    let a = take cells
    let input = TaskCompletionSource<string>()
    a.Input <- input
    Assert.True(cells.IsRunning(gen, a))

    cells.NextGeneration() |> ignore
    cells.CancelRunning "The session was reset."
    cells.CancelWaiting "Not run."

    Assert.Equal<CellState list>([ Cancelled; Cancelled; Cancelled ], states cells)
    Assert.Equal("The session was reset.", output a)
    Assert.Equal("Not run.", output cells.All[2])
    // The program that waits for a line gets the end of the input.
    Assert.True input.Task.IsCompletedSuccessfully
    Assert.Null input.Task.Result
    // The late reply of the old process is for no cell.
    Assert.False(cells.IsRunning(gen, a))
    cells.Complete ok
    Assert.Equal(Cancelled, a.State)

[<Fact>]
let ``a late reply of the old process is not for the cell that runs now`` () =
    let cells = started ()
    add cells "a" |> ignore
    let gen = cells.Generation
    let a = take cells
    cells.NextGeneration() |> ignore
    cells.CancelRunning ""
    let b = add cells "b"
    take cells |> ignore

    Assert.False(cells.IsRunning(gen, a))
    Assert.False(cells.IsRunning(cells.Generation, a))
    Assert.False(cells.IsRunning(gen, b))
    Assert.True(cells.IsRunning(cells.Generation, b))

[<Fact>]
let ``the end of the process fails the running cell`` () =
    let cells = started ()
    let a = add cells "a"
    take cells |> ignore
    cells.FailRunning({ typeName = "Session ended"; message = "exit code 1"; text = "" }, "C:\\")

    Assert.Equal(Failed, a.State)
    Assert.Equal("exit code 1", a.Result.Value.error.message)
    Assert.Null cells.Running

[<Fact>]
let ``only the cells of the process of now have values`` () =
    let cells = started ()
    cells.AddRestored [ restored 1 "old" Succeeded ]

    for code in [ "a"; "bad"; "b" ] do
        add cells code |> ignore

    runAll (fun c -> if c = "bad" then failed else ok) cells |> ignore
    let lost = cells.WithValues()
    Assert.Equal<string list>([ "a"; "b" ], [ for c in lost -> c.Code ])

    cells.NextGeneration() |> ignore
    Assert.Empty(cells.WithValues())
    Assert.False(cells.IsFromThisProcess lost[0])

    cells.AddAgain(lost, false, noOrigin)
    succeed cells
    Assert.Equal<string list>([ "a"; "b" ], [ for c in cells.WithValues() -> c.Code ])
    Assert.Equal<string list>([ "old"; "a"; "bad"; "b"; "a"; "b" ], codes cells)

[<Fact>]
let ``in a notebook, the lost cells run in their places`` () =
    let cells = started ()

    for code in [ "a"; "b"; "c" ] do
        add cells code |> ignore

    succeed cells
    let lost = cells.WithValues()
    cells.NextGeneration() |> ignore
    cells.Delete cells.All[1]
    cells.AddAgain(lost, true, noOrigin)

    Assert.Equal<string list>([ "a"; "c" ], runAll (fun _ -> ok) cells)
    Assert.Equal<string list>([ "a"; "c" ], codes cells)

[<Fact>]
let ``the restored cells that succeeded run again as one batch`` () =
    let cells = started ()

    cells.AddRestored
        [ restored 3 "a" Succeeded
          restored 4 "failed before" Failed
          restored 5 "bad" Succeeded
          restored 6 "c" Succeeded ]

    // The origins can need the cells in the transcript.
    let origin (c: Cell) =
        Assert.Contains(c, cells.All)
        Origin("C:\\Demo.fsx", c.Number, c.Number)

    cells.AddRestoredAgain(false, origin)
    Assert.Equal<string list>([ "a"; "bad"; "c" ], codes cells)
    Assert.Equal<int list>([ 7; 8; 9 ], numbers cells)
    Assert.Equal(5, cells.All[1].Origin.FirstLine)
    Assert.Equal<string list>([ "a"; "bad" ], runAll (fun c -> if c = "bad" then failed else ok) cells)
    Assert.Equal(Cancelled, cells.All[2].State)

[<Fact>]
let ``in a notebook, the restored cells run in their places`` () =
    let cells = started ()
    cells.AddRestored [ restored 1 "a" Succeeded; restored 2 "b" Failed ]
    add cells "new" |> ignore
    succeed cells
    cells.AddRestoredAgain(true, noOrigin)

    Assert.Equal<string list>([ "a"; "b" ], runAll (fun _ -> ok) cells)
    Assert.Equal<string list>([ "a"; "b"; "new" ], codes cells)

[<Fact>]
let ``numbers start at 1 after Reset and Clear, in either order`` () =
    let next (cells: SessionCells) = (add cells "x").Number

    let run () =
        let cells = started ()
        add cells "a" |> ignore
        add cells "b" |> ignore
        succeed cells
        cells

    let resetClear = run ()
    resetClear.NextGeneration() |> ignore
    resetClear.RestartNumbers()
    resetClear.Clear()
    Assert.Equal(1, next resetClear)

    let clearReset = run ()
    clearReset.Clear()
    clearReset.NextGeneration() |> ignore
    clearReset.RestartNumbers()
    Assert.Equal(1, next clearReset)

    // The process keeps the values of the old numbers.
    let clear = run ()
    clear.Clear()
    Assert.Equal(3, next clear)

    let reset = run ()
    reset.NextGeneration() |> ignore
    reset.RestartNumbers()
    Assert.Equal(3, next reset)

[<Fact>]
let ``Clear and Delete keep the cells that did not finish`` () =
    let cells = started ()
    add cells "a" |> ignore
    succeed cells
    let running = add cells "b"
    let waiting = add cells "c"
    take cells |> ignore
    cells.Delete running
    cells.Delete waiting
    cells.Clear()
    Assert.Equal<string list>([ "b"; "c" ], codes cells)

[<Fact>]
let ``a cell moves only inside the transcript`` () =
    let cells = started ()

    for code in [ "a"; "b"; "c" ] do
        add cells code |> ignore

    cells.Move(cells.All[0], -1)
    cells.Move(cells.All[2], 1)
    Assert.Equal<string list>([ "a"; "b"; "c" ], codes cells)
    cells.Move(cells.All[0], 1)
    Assert.Equal<string list>([ "b"; "a"; "c" ], codes cells)

[<Fact>]
let ``output goes to the running cell, else to the newest, else to a new one`` () =
    let cells = started ()
    let made = cells.OutputTarget()
    Assert.Equal(Succeeded, made.State)
    Assert.Same(made, cells.OutputTarget())
    Assert.False cells.HasWaiting

    let a = add cells "a"
    let b = add cells "b"
    take cells |> ignore
    Assert.Same(a, cells.OutputTarget())
    cells.Complete ok
    Assert.Same(b, cells.OutputTarget())

[<Fact>]
let ``a handler that throws does not stop the session`` () =
    let errors = Collections.Generic.List<string>()
    let cells = SessionCells((fun () -> 100), (fun name _ -> errors.Add name))
    cells.NextGeneration() |> ignore
    cells.Completed.Add(fun _ -> failwith "handler")
    add cells "a" |> ignore
    let b = add cells "b"
    take cells |> ignore
    cells.Complete ok

    Assert.Equal<string list>([ "completed" ], List.ofSeq errors)
    Assert.Null cells.Running
    Assert.Same(b, take cells)
