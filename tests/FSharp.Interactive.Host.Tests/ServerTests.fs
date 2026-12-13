/// The host as the window uses it: a separate process, JSON-RPC over a named pipe.
module FSharp.Interactive.Host.Tests.ServerTests

open System
open System.Collections.Concurrent
open System.Diagnostics
open System.IO
open System.IO.Pipes
open System.Threading.Tasks
open Xunit
open StreamJsonRpc

open FSharp.Interactive.Protocol

/// What the window registers: console output and requests for input.
type WindowTarget() =
    let output = ConcurrentQueue<OutputNotification>()
    member _.Received = output

    [<JsonRpcMethod(Methods.Output, UseSingleObjectParameterDeserialization = true)>]
    member _.Output(notification: OutputNotification) = output.Enqueue notification

    [<JsonRpcMethod(Methods.ReadLine)>]
    member _.ReadLine() = "typed by the user"

let private hostPath () =
    Path.Combine(AppContext.BaseDirectory, "FSharp.Interactive.Host.dll")

[<Fact>]
let ``a session over the pipe`` () =
    let pipe = $"fsi-test-{Guid.NewGuid():N}"

    let info =
        ProcessStartInfo(
            "dotnet",
            $"\"{hostPath ()}\" {CommandLine.Pipe}{pipe} {CommandLine.Parent}{Environment.ProcessId} --",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        )

    use host = Process.Start info

    try
        use client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous)
        client.Connect 20000
        let window = WindowTarget()
        use rpc = new JsonRpc(new HeaderDelimitedMessageHandler(client, client, new JsonMessageFormatter()))
        rpc.AddLocalRpcTarget window
        rpc.StartListening()

        let init = rpc.InvokeAsync<InitializeResult>(Methods.Initialize).GetAwaiter().GetResult()
        Assert.Equal(host.Id, init.processId)
        Assert.StartsWith(".NET", init.runtime)

        let run code =
            rpc.InvokeWithParameterObjectAsync<ExecuteResult>(Methods.Execute, { code = code; sourcePath = null; startLine = 0; directory = null; debugBreak = false })
            |> _.GetAwaiter().GetResult()

        let r = run "printfn \"hi\"; 40 + 2"
        Assert.True(r.success, sprintf "%A" r)
        Assert.Equal("42", (r.values |> Array.find (fun v -> v.name = "it")).text)
        let printed = window.Received |> Seq.filter (fun n -> n.stream = "out") |> Seq.map _.text |> String.concat ""
        Assert.Equal("hi" + Environment.NewLine, printed)

        // Text that is not ASCII goes through the pipe both ways: code, values and output.
        let unicode = run "let greeting = \"Zażółć gęślą jaźń, 日本語, Üü €\"\nprintfn \"%s\" greeting"
        Assert.True(unicode.success, sprintf "%A" unicode)
        Assert.Equal("\"Zażółć gęślą jaźń, 日本語, Üü €\"", (unicode.values |> Array.find (fun v -> v.name = "greeting")).text)
        let printedUnicode = window.Received |> Seq.filter (fun n -> n.stream = "out") |> Seq.map _.text |> String.concat ""
        Assert.Contains("Zażółć gęślą jaźń, 日本語, Üü €", printedUnicode)

        let input = run "let line = System.Console.ReadLine()"
        Assert.Equal("\"typed by the user\"", (input.values |> Array.find (fun v -> v.name = "line")).text)

        let rows = rpc.InvokeWithParameterObjectAsync<ValueInfo[]>(Methods.Expand, { handle = (run "[1; 2]").values[0].handle }).GetAwaiter().GetResult()
        Assert.Equal(2, rows.Length)

        rpc.InvokeAsync(Methods.Shutdown).GetAwaiter().GetResult()
        Assert.True(host.WaitForExit 10000, "the host did not exit after shutdown")
    finally
        if not host.HasExited then host.Kill()
