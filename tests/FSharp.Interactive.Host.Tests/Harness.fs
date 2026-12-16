module FSharp.Interactive.Host.Tests.Harness

open System
open System.Collections.Concurrent
open System.Threading.Tasks

open FSharp.Interactive.Protocol
open FSharp.Interactive.Host
open FSharp.Interactive.Host.ConsoleCapture
open FSharp.Interactive.Host.Session

/// A session in this process, with its console output collected, and these F# Interactive
/// arguments.
type TestSession(arguments: string[]) =
    let output = OutputChannel(10)
    let received = ConcurrentQueue<OutputNotification>()
    do output.Attach(received.Enqueue)
    let session = HostSession(arguments, output)

    new() = TestSession([||])

    member _.Execute(request: ExecuteRequest) = session.Execute request
    member _.Interrupt() = session.Interrupt()
    member _.Expand(handle: int) = session.Expand handle
    member _.Table(handle: int) = session.Table handle
    member _.Image(handle: int) = session.Image handle
    member _.Complete(position: TextPosition) = session.Complete position
    member _.CompletionDetail(request: CompletionDetailRequest) = session.CompletionDetail request
    member _.QuickInfo(position: TextPosition) = session.QuickInfo position
    member _.SignatureHelp(position: TextPosition) = session.SignatureHelp position
    member _.Check(code: string) = session.Check code
    member _.CheckWith(code: string, token: Threading.CancellationToken) = session.Check(code, token)
    member _.Variables() = session.Variables()

    member _.Run(code: string) =
        session.Execute { code = code; sourcePath = null; startLine = 0; directory = null; debugBreak = false }
        |> _.GetAwaiter().GetResult()

    member _.RunFrom(code: string, sourcePath: string, startLine: int, directory: string) =
        session.Execute { code = code; sourcePath = sourcePath; startLine = startLine; directory = directory; debugBreak = false }
        |> _.GetAwaiter().GetResult()

    /// Everything written to the console so far, per stream, and forget it.
    member _.TakeOutput(stream: string) =
        let all = ResizeArray()
        let mutable item = Unchecked.defaultof<_>

        while received.TryDequeue(&item) do
            all.Add item

        all |> Seq.filter (fun n -> n.stream = stream) |> Seq.map _.text |> String.concat ""

    member _.Value(result: ExecuteResult, name: string) =
        result.values |> Array.find (fun v -> v.name = name)

let wait (t: Task<'T>) = t.GetAwaiter().GetResult()

/// One session for the tests of a class: creating one takes a couple of seconds.
type SessionFixture() =
    let session = TestSession()
    member _.Get = session

    interface IDisposable with
        member _.Dispose() = ()
