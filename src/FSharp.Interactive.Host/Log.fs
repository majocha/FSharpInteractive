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

let write (message: string) =
    try
        lock gate (fun () ->
            Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
            File.AppendAllText(path, $"{DateTime.Now:``HH:mm:ss.fff``} [host:{pid}] {message}{Environment.NewLine}"))
    with _ ->
        ()

let exn (context: string) (e: exn) = write $"{context} failed: {e}"
