/// The JSON-RPC endpoint the window talks to (Protocol.fs has the messages).
module FSharp.Interactive.Host.Server

open System
open System.IO.Pipes
open System.Threading
open System.Threading.Tasks

open StreamJsonRpc

open FSharp.Interactive.Protocol
open FSharp.Interactive.Host.ConsoleCapture
open FSharp.Interactive.Host.Session

/// The methods the window can call. Public, because StreamJsonRpc invokes them by reflection. A
/// CancellationToken parameter is cancelled when the window cancels its request.
[<Sealed>]
type RpcTarget internal (session: HostSession, shutdown: TaskCompletionSource<unit>) =

    [<JsonRpcMethod(Methods.Initialize)>]
    member _.Initialize() = session.Initialize()

    [<JsonRpcMethod(Methods.Execute, UseSingleObjectParameterDeserialization = true)>]
    member _.Execute(request: ExecuteRequest) = session.Execute request

    [<JsonRpcMethod(Methods.Interrupt)>]
    member _.Interrupt() = session.Interrupt()

    [<JsonRpcMethod(Methods.SetPrintWidth)>]
    member _.SetPrintWidth(width: int) =
        if width >= 20 then
            FSharp.Compiler.Interactive.Settings.fsi.PrintWidth <- width

    [<JsonRpcMethod(Methods.Complete, UseSingleObjectParameterDeserialization = true)>]
    member _.Complete(position: TextPosition, token: CancellationToken) = session.Complete(position, token)

    [<JsonRpcMethod(Methods.CompletionDetail, UseSingleObjectParameterDeserialization = true)>]
    member _.CompletionDetail(request: CompletionDetailRequest, token: CancellationToken) =
        session.CompletionDetail(request, token)

    [<JsonRpcMethod(Methods.QuickInfo, UseSingleObjectParameterDeserialization = true)>]
    member _.QuickInfo(position: TextPosition, token: CancellationToken) = session.QuickInfo(position, token)

    [<JsonRpcMethod(Methods.SignatureHelp, UseSingleObjectParameterDeserialization = true)>]
    member _.SignatureHelp(position: TextPosition, token: CancellationToken) = session.SignatureHelp(position, token)

    [<JsonRpcMethod(Methods.Check, UseSingleObjectParameterDeserialization = true)>]
    member _.Check(position: TextPosition, token: CancellationToken) = session.Check(position.code, token)

    [<JsonRpcMethod(Methods.Expand, UseSingleObjectParameterDeserialization = true)>]
    member _.Expand(request: HandleRequest) = session.Expand request.handle

    [<JsonRpcMethod(Methods.Table, UseSingleObjectParameterDeserialization = true)>]
    member _.Table(request: HandleRequest) = session.Table request.handle

    [<JsonRpcMethod(Methods.Image, UseSingleObjectParameterDeserialization = true)>]
    member _.Image(request: HandleRequest) = session.Image request.handle

    [<JsonRpcMethod(Methods.Chart, UseSingleObjectParameterDeserialization = true)>]
    member _.Chart(request: HandleRequest) = session.Chart request.handle

    [<JsonRpcMethod(Methods.Variables)>]
    member _.Variables() = session.Variables()

    [<JsonRpcMethod(Methods.Shutdown)>]
    member _.Shutdown() = shutdown.TrySetResult() |> ignore

/// Serves one window over the pipe until it disconnects or asks to shut down. The session is
/// created at once, in parallel with waiting for the window to connect.
let run (pipeName: string) (arguments: string[]) =
    let output = OutputChannel(40)
    let mutable rpc: JsonRpc = null

    let readLine () =
        match rpc with
        | null -> null
        | connection ->
            // The evaluation thread reads, and an interrupt aborts it. An abort during a write
            // would stop a message on the pipe in the middle, so another thread writes. An abort
            // while this thread waits does no harm.
            Task
                .Run<string>(fun () ->
                    output.Flush()
                    connection.InvokeAsync<string>(Methods.ReadLine))
                .GetAwaiter()
                .GetResult()

    Console.SetOut(new CapturingWriter(output, "out"))
    Console.SetError(new CapturingWriter(output, "err"))
    Console.SetIn(new WindowReader(readLine))

    AppDomain.CurrentDomain.UnhandledException.Add(fun e ->
        output.Write("err", $"Unhandled exception, the session ends: {e.ExceptionObject}{Environment.NewLine}")
        output.Flush())

    TaskScheduler.UnobservedTaskException.Add(fun e ->
        output.Write("err", $"Unobserved task exception: {e.Exception.InnerException}{Environment.NewLine}")
        e.SetObserved())

    let session = HostSession(arguments, output)

    // CurrentUserOnly: no other user can connect and run code as this one.
    use pipe =
        new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous ||| PipeOptions.CurrentUserOnly
        )

    pipe.WaitForConnection()
    Log.write "window connected"

    let shutdown = TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously)
    let formatter = new JsonMessageFormatter()
    let connection = new JsonRpc(new HeaderDelimitedMessageHandler(pipe, pipe, formatter))
    connection.AddLocalRpcTarget(RpcTarget(session, shutdown), JsonRpcTargetOptions(AllowNonPublicInvocation = false))
    rpc <- connection

    // A request, not a notification: the window replies when it has room for more output. So a
    // program that writes without end waits for the window (OutputChannel's limit), and the
    // window stays responsive.
    output.Attach(fun notification ->
        connection.InvokeWithParameterObjectAsync(Methods.Output, notification).GetAwaiter().GetResult())

    connection.StartListening()

    let finished = Task.WaitAny(connection.Completion, shutdown.Task)

    if finished = 1 then
        // Let the reply to the shutdown request reach the window first.
        Task.Delay(200).Wait()

    Log.write "window disconnected"
    connection.Dispose()
