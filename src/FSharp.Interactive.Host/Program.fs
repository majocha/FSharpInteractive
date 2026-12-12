/// FSharp.Interactive.Host --pipe:<name> [--parent:<pid>] [-- <F# Interactive options>]
module FSharp.Interactive.Host.Program

open System
open System.Diagnostics

open FSharp.Interactive.Protocol

/// Exit when the window's process does, so that a crashed devenv leaves no session behind.
let private watchParent (pid: int) =
    try
        let parent = Process.GetProcessById pid
        parent.EnableRaisingEvents <- true
        parent.Exited.Add(fun _ -> exit 0)

        if parent.HasExited then
            exit 0
    with :? ArgumentException ->
        exit 0

[<EntryPoint>]
let main argv =
    let split = argv |> Array.tryFindIndex ((=) CommandLine.SessionArguments)

    let own, session =
        match split with
        | Some i -> argv[.. i - 1], argv[i + 1 ..]
        | None -> argv, [||]

    let option (prefix: string) =
        own
        |> Array.tryPick (fun a -> if a.StartsWith(prefix, StringComparison.Ordinal) then Some(a.Substring prefix.Length) else None)

    match option CommandLine.Pipe with
    | None ->
        eprintfn "FSharp.Interactive.Host is started by the F# Interactive window: --pipe:<name> [--parent:<pid>] [-- <fsi options>]"
        2
    | Some pipe ->
        option CommandLine.Parent |> Option.iter (int >> watchParent)
        Log.write $"""started on {Runtime.InteropServices.RuntimeInformation.FrameworkDescription}: {String.Join(" ", argv)}"""

        try
            Server.run pipe session
            0
        with e ->
            Log.exn "server" e
            eprintfn "%O" e
            1
