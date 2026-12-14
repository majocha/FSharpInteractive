/// The host's diagnostic log: %FSHARP_INTERACTIVE_LOG% if set, otherwise
/// %LOCALAPPDATA%\FSharpInteractive\host.log. Startup, failures and timings only.
module internal FSharp.Interactive.Host.Log

open System
open System.Diagnostics
open System.IO

let private path =
    match Environment.GetEnvironmentVariable "FSHARP_INTERACTIVE_LOG" with
    | null
    | "" -> Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "FSharpInteractive", "host.log")
    | p -> p

let private gate = obj ()
let private pid = Process.GetCurrentProcess().Id
let mutable private writes = 0

/// Above this size, the log starts over.
let private limit = 1024L * 1024L

let write (message: string) =
    try
        lock gate (fun () ->
            // Each session starts a process, and all of them append to the file: each one checks
            // the size at its first write, then from time to time.
            if writes % 500 = 0 then
                Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore

                if File.Exists path && FileInfo(path).Length > limit then
                    File.Delete path

            writes <- writes + 1
            File.AppendAllText(path, $"{DateTime.Now:``HH:mm:ss.fff``} [host:{pid}] {message}{Environment.NewLine}"))
    with _ ->
        ()

let exn (context: string) (e: exn) = write $"{context} failed: {e}"
