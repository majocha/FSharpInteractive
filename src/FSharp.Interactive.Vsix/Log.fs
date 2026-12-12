/// A trace file for problems users report: %LOCALAPPDATA%\FSharpInteractive\vsix.log.
module FSharp.Interactive.Log

open System
open System.IO

let folder =
    Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "FSharpInteractive")

let path = Path.Combine(folder, "vsix.log")

let private gate = obj ()
let mutable private started = false

let write (message: string) =
    try
        lock gate (fun () ->
            if not started then
                started <- true
                Directory.CreateDirectory folder |> ignore

                // Keep the file small: start over when it is big.
                if File.Exists path && FileInfo(path).Length > 2L * 1024L * 1024L then
                    File.Delete path

            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine))
    with _ ->
        ()

let exn (context: string) (e: exn) = write $"{context}: {e}"
