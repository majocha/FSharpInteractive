/// Starts the host process (FSharp.Interactive.Host, in the VSIX's Host folder) and talks to it
/// over JSON-RPC on a named pipe (Protocol.fs).
module FSharp.Interactive.HostConnection

open System
open System.Diagnostics
open System.IO
open System.IO.Pipes
open System.Text
open System.Threading
open System.Threading.Tasks

open StreamJsonRpc

open FSharp.Interactive.Protocol

/// The methods the host calls in the window. Public: StreamJsonRpc finds them by reflection.
[<Sealed>]
type WindowTarget(onOutput: OutputNotification -> unit, onReadLine: unit -> Task<string>) =
    [<JsonRpcMethod(Methods.Output, UseSingleObjectParameterDeserialization = true)>]
    member _.Output(notification: OutputNotification) = onOutput notification

    [<JsonRpcMethod(Methods.ReadLine)>]
    member _.ReadLine() : Task<string> = onReadLine ()

/// The host's own folder in the VSIX; FSHARP_INTERACTIVE_HOST can name another one (development).
let hostPath () =
    match Environment.GetEnvironmentVariable "FSHARP_INTERACTIVE_HOST" with
    | path when not (String.IsNullOrEmpty path) && File.Exists path -> path
    | _ ->
        let here = Path.GetDirectoryName(typeof<WindowTarget>.Assembly.Location)
        Path.Combine(here, "Host", "FSharp.Interactive.Host.dll")

/// dotnet.exe: DOTNET_ROOT, then Program Files, then PATH.
let findDotnet () =
    let candidates =
        seq {
            match Environment.GetEnvironmentVariable "DOTNET_ROOT" with
            | null
            | "" -> ()
            | root -> Path.Combine(root, "dotnet.exe")

            Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.ProgramFiles, "dotnet", "dotnet.exe")

            match Environment.GetEnvironmentVariable "PATH" with
            | null -> ()
            | path ->
                for folder in path.Split(';') do
                    if not (String.IsNullOrWhiteSpace folder) then
                        let candidate = try Path.Combine(folder.Trim('"'), "dotnet.exe") with _ -> ""
                        candidate
        }

    candidates |> Seq.tryFind (fun p -> not (String.IsNullOrEmpty p) && File.Exists p)

/// Quotes one argument the way CommandLineToArgvW reads it back.
let quote (arg: string) =
    if arg.Length > 0 && arg.IndexOfAny([| ' '; '\t'; '"' |]) < 0 then
        arg
    else
        let sb = StringBuilder("\"")
        let mutable backslashes = 0

        for c in arg do
            match c with
            | '\\' -> backslashes <- backslashes + 1
            | '"' ->
                sb.Append('\\', backslashes * 2 + 1).Append('"') |> ignore
                backslashes <- 0
            | c ->
                sb.Append('\\', backslashes).Append(c) |> ignore
                backslashes <- 0

        sb.Append('\\', backslashes * 2).Append('"').ToString()

/// A running host process and its connection.
[<Sealed>]
type Connection internal (proc: Process, rpc: JsonRpc, stderr: StringBuilder, exited: Task<int>) =
    let mutable disposed = false
    let processId = proc.Id

    // The Process object holds handles and the readers of the redirected output: it goes when the
    // process has ended, for each way to end (Kill, Reset, a crash, exit).
    do exited.ContinueWith(fun (_: Task<int>) -> try proc.Dispose() with _ -> ()) |> ignore

    member _.ProcessId = processId

    /// Completes with the exit code when the process ends.
    member _.Exited = exited

    /// What the process wrote to its own stderr: the .NET host's errors, crashes.
    member _.StandardError = lock stderr (fun () -> stderr.ToString())

    member _.Initialize() = rpc.InvokeAsync<InitializeResult>(Methods.Initialize)

    member _.Execute(request: ExecuteRequest) =
        rpc.InvokeWithParameterObjectAsync<ExecuteResult>(Methods.Execute, request)

    member _.Interrupt() = rpc.InvokeAsync<InterruptResult>(Methods.Interrupt)

    member _.SetPrintWidth(width: int) = rpc.InvokeAsync(Methods.SetPrintWidth, width)

    member _.Complete(position: TextPosition, token: CancellationToken) =
        rpc.InvokeWithParameterObjectAsync<CompletionList>(Methods.Complete, position, token)

    member _.CompletionDetail(request: CompletionDetailRequest, token: CancellationToken) =
        rpc.InvokeWithParameterObjectAsync<QuickInfoResult>(Methods.CompletionDetail, request, token)

    member _.QuickInfo(position: TextPosition, token: CancellationToken) =
        rpc.InvokeWithParameterObjectAsync<QuickInfoResult>(Methods.QuickInfo, position, token)

    member _.Check(position: TextPosition, token: CancellationToken) =
        rpc.InvokeWithParameterObjectAsync<Diagnostic[]>(Methods.Check, position, token)

    member _.Expand(handle: int) =
        rpc.InvokeWithParameterObjectAsync<ValueInfo[]>(Methods.Expand, ({ handle = handle }: HandleRequest))

    member _.Table(handle: int) =
        rpc.InvokeWithParameterObjectAsync<TableResult>(Methods.Table, ({ handle = handle }: HandleRequest))

    member _.Image(handle: int) =
        rpc.InvokeWithParameterObjectAsync<ImageResult>(Methods.Image, ({ handle = handle }: HandleRequest))

    member _.Chart(handle: int) =
        rpc.InvokeWithParameterObjectAsync<ChartResult>(Methods.Chart, ({ handle = handle }: HandleRequest))

    member _.Variables() = rpc.InvokeAsync<ValueInfo[]>(Methods.Variables)

    /// Ends the process now. Code that hangs cannot stop a graceful shutdown, so there is none.
    member _.Kill() =
        if not disposed then
            disposed <- true

            try
                rpc.Dispose()
            with _ ->
                ()

            try
                if not exited.IsCompleted then
                    proc.Kill()
            with e ->
                Log.exn "kill host" e

    interface IDisposable with
        member this.Dispose() = this.Kill()

/// The environment variables VS sets for its own MSBuild. In the host they would make
/// `#r "nuget: ..."` and SDK resolution use VS's MSBuild instead of the .NET SDK's.
let private isVsBuildVariable (name: string) =
    name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase)
    || name.Equals("MSBUILD_EXE_PATH", StringComparison.OrdinalIgnoreCase)
    || name.Equals("VSINSTALLDIR", StringComparison.OrdinalIgnoreCase)
    || name.Equals("VisualStudioVersion", StringComparison.OrdinalIgnoreCase)

/// Starts a host process in `workingDirectory` with these F# Interactive arguments and connects.
let start
    (arguments: string[])
    (workingDirectory: string)
    (onOutput: OutputNotification -> unit)
    (onReadLine: unit -> Task<string>)
    : Task<Connection> =
    task {
        let host = hostPath ()

        if not (File.Exists host) then
            failwith $"The F# Interactive host is missing: {host}. Repair or reinstall the extension."

        let dotnet =
            match findDotnet () with
            | Some d -> d
            | None -> failwith "Cannot find dotnet.exe. Install the .NET SDK (10 or newer) from https://dot.net."

        let pipeName = $"fsi-{Guid.NewGuid():N}"

        let commandLine =
            [|
                quote host
                CommandLine.Pipe + pipeName
                CommandLine.Parent + string (Process.GetCurrentProcess().Id)
                CommandLine.SessionArguments
                yield! arguments |> Array.map quote
            |]
            |> String.concat " "

        let info =
            ProcessStartInfo(
                dotnet,
                commandLine,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                WorkingDirectory = (if Directory.Exists workingDirectory then workingDirectory else Environment.CurrentDirectory),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            )

        for name in info.EnvironmentVariables.Keys |> Seq.cast<string> |> Seq.toArray do
            if isVsBuildVariable name then
                info.EnvironmentVariables.Remove name

        // Colors in programs that check for a terminal (Spectre.Console and others).
        info.EnvironmentVariables["DOTNET_SYSTEM_CONSOLE_ALLOW_ANSI_COLOR_REDIRECTION"] <- "1"

        Log.write $"starting host: {dotnet} {commandLine}"
        let proc = new Process(StartInfo = info, EnableRaisingEvents = true)
        let stderr = StringBuilder()
        let exited = TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously)

        let collect (e: DataReceivedEventArgs) =
            if not (isNull e.Data) then
                lock stderr (fun () ->
                    if stderr.Length < 64 * 1024 then
                        stderr.AppendLine e.Data |> ignore)

        proc.ErrorDataReceived.Add collect
        proc.OutputDataReceived.Add collect

        proc.Exited.Add(fun _ ->
            let code = try proc.ExitCode with _ -> -1
            Log.write $"host {proc.Id} exited: {code}"
            exited.TrySetResult code |> ignore)

        if not (proc.Start()) then
            failwith "The F# Interactive host did not start."

        let pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous)

        // A host that does not connect (it hangs at startup, or the connect times out) must not
        // stay as a process that nothing knows.
        let fail () =
            pipe.Dispose()

            try
                if not proc.HasExited then
                    proc.Kill()
            with e ->
                Log.exn "kill host" e

            proc.Dispose()

        try
            proc.BeginErrorReadLine()
            proc.BeginOutputReadLine()

            use timeout = new CancellationTokenSource(TimeSpan.FromSeconds 60.0)
            let connect = pipe.ConnectAsync(timeout.Token)
            let! first = Task.WhenAny(connect, exited.Task :> Task)

            if first <> connect then
                let errors = lock stderr (fun () -> stderr.ToString().Trim())
                failwith $"The F# Interactive host stopped at startup (exit code {exited.Task.Result}).{Environment.NewLine}{errors}"

            do! connect

            let formatter = new JsonMessageFormatter()
            let rpc = new JsonRpc(new HeaderDelimitedMessageHandler(pipe, pipe, formatter))
            rpc.AddLocalRpcTarget(WindowTarget(onOutput, onReadLine))
            rpc.StartListening()
            return new Connection(proc, rpc, stderr, exited.Task)
        with e ->
            fail ()
            return raise e
    }
