/// One submission: its code, state, output, result and place in the source.
namespace FSharp.Interactive

open System
open System.Collections.Generic
open System.IO
open System.Threading.Tasks

open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic.Terminal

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

    /// The session process that ran the cell (SessionCells.Generation); 0 when no process ran it.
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
