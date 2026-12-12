/// The program's console, redirected to the window: Console.Out and Console.Error become
/// notifications, Console.In asks the window for a line, and what F# Interactive itself prints
/// ("val x: int = 1") is kept apart, as the echo of each submission.
module internal FSharp.Interactive.Host.ConsoleCapture

open System
open System.IO
open System.Text
open System.Threading

open FSharp.Interactive.Protocol

/// Buffers console text and sends it in batches: at most every `interval` ms while the program
/// writes, and at once on Flush (before a submission's result goes out, so output never arrives
/// after the result it belongs to). Until a sender is attached, text accumulates.
[<Sealed>]
type OutputChannel(interval: int) =
    let gate = obj ()
    let sendGate = obj ()
    let pending = ResizeArray<struct (string * StringBuilder)>()
    let mutable sender: (OutputNotification -> unit) option = None
    let mutable timer: Timer = null
    let mutable sequence = 0L

    /// Batches above this size go out without waiting for the timer.
    let eagerSize = 32 * 1024

    let take () =
        lock gate (fun () ->
            let batch = pending.ToArray()
            pending.Clear()
            batch)

    let send () =
        // One sender at a time, so that batches go out in the order they were taken.
        lock sendGate (fun () ->
            match sender with
            | None -> ()
            | Some send ->
                for struct (stream, text) in take () do
                    try
                        sequence <- sequence + 1L
                        send { stream = stream; text = text.ToString(); sequence = sequence }
                    with e ->
                        Log.exn "output" e)

    /// The sequence number of the last notification sent.
    member _.Sequence = lock sendGate (fun () -> sequence)

    member _.Write(stream: string, text: string) =
        if not (String.IsNullOrEmpty text) then
            let size =
                lock gate (fun () ->
                    let n = pending.Count

                    if n > 0 && (let struct (s, _) = pending[n - 1] in s = stream) then
                        let struct (_, sb) = pending[n - 1]
                        sb.Append(text).Length
                    else
                        pending.Add(struct (stream, StringBuilder(text)))
                        text.Length)

            if size >= eagerSize then
                send ()

    member _.Attach(notify: OutputNotification -> unit) =
        lock sendGate (fun () -> sender <- Some notify)
        timer <- new Timer((fun _ -> send ()), null, interval, interval)

    member _.Flush() = send ()

/// A TextWriter that feeds one stream of an OutputChannel.
[<Sealed>]
type CapturingWriter(channel: OutputChannel, stream: string) =
    inherit TextWriter()

    override _.Encoding = Encoding.UTF8
    override _.Write(value: char) = channel.Write(stream, string value)
    override _.Write(value: string) = channel.Write(stream, value)

    override _.Write(buffer: char[], index: int, count: int) =
        channel.Write(stream, String(buffer, index, count))

    override _.Write(buffer: ReadOnlySpan<char>) = channel.Write(stream, buffer.ToString())
    override this.WriteLine(value: string) = channel.Write(stream, value + this.NewLine)
    override _.Flush() = ()

/// Collects what F# Interactive prints about each submission. Take() returns it and starts over.
[<Sealed>]
type EchoWriter() =
    inherit TextWriter()
    let gate = obj ()
    let text = StringBuilder()

    override _.Encoding = Encoding.UTF8
    override _.Write(value: char) = lock gate (fun () -> text.Append value |> ignore)

    override _.Write(value: string) =
        lock gate (fun () -> text.Append value |> ignore)

    override _.Write(buffer: char[], index: int, count: int) =
        lock gate (fun () -> text.Append(buffer, index, count) |> ignore)

    member _.Take() =
        lock gate (fun () ->
            let result = text.ToString()
            text.Clear() |> ignore
            result)

/// Console.In: a line at a time from the window (`readLine` returns null at end of input).
[<Sealed>]
type WindowReader(readLine: unit -> string) =
    inherit TextReader()
    let gate = obj ()
    let mutable line: string = null
    let mutable position = 0
    let mutable ended = false

    /// Makes sure there is unread text, asking the window for the next line when needed.
    let fill () =
        if not ended && (isNull line || position >= line.Length) then
            match readLine () with
            | null ->
                ended <- true
                line <- null
            | text ->
                line <- text + "\n"
                position <- 0

    override _.Peek() =
        lock gate (fun () ->
            fill ()
            if ended then -1 else int line[position])

    override _.Read() =
        lock gate (fun () ->
            fill ()

            if ended then
                -1
            else
                let c = line[position]
                position <- position + 1
                int c)

    override _.ReadLine() =
        lock gate (fun () ->
            fill ()

            if ended then
                null
            else
                let rest = line.Substring(position).TrimEnd('\n', '\r')
                line <- null
                position <- 0
                rest)

    override this.Read(buffer: char[], index: int, count: int) =
        lock gate (fun () ->
            fill ()

            if ended then
                0
            else
                let n = min count (line.Length - position)
                line.CopyTo(position, buffer, index, n)
                position <- position + n
                n)
