/// A trace file for problems users report: %LOCALAPPDATA%\FSharpInteractive\vsix.log.
module FSharp.Interactive.Log

open System
open System.IO

let folder =
    Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "FSharpInteractive")

let path = Path.Combine(folder, "vsix.log")

/// The folder of the files that this Visual Studio instance keeps (Transcript.dataFolder). The log
/// stays in `folder` for all instances.
let dataFolder =
    FSharp.Interactive.Logic.Transcript.dataFolder
        (Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData)
        (FSharp.Interactive.Logic.Transcript.rootSuffix (Environment.GetCommandLineArgs()))

let private gate = obj ()
let mutable private started = false
let mutable private writes = 0

let write (message: string) =
    try
        lock gate (fun () ->
            if not started then
                started <- true
                Directory.CreateDirectory folder |> ignore

            // Keep the file small: start over when it is big. Visual Studio can run for days, so
            // the check is not only at the start.
            if writes % 500 = 0 && File.Exists path && FileInfo(path).Length > 2L * 1024L * 1024L then
                File.Delete path

            writes <- writes + 1

            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine))
    with _ ->
        ()

let exn (context: string) (e: exn) = write $"{context}: {e}"
