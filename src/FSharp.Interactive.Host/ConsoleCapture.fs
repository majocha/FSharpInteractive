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
///
/// Write only buffers. A sender thread does the sending, so that an interrupt, which aborts the
/// evaluation thread, never stops in the middle of a message on the pipe. The sender waits for
/// the window to take each message, and Write waits when the buffer is full: so the program
/// writes only as fast as the window shows its output.
[<Sealed>]
type OutputChannel(interval: int) =
    let gate = obj ()
    let sendGate = obj ()
    // Consecutive text of one stream is one entry, so a batch is as few notifications as the
    // order of stdout and stderr allows.
    let pending = ResizeArray<struct (string * StringBuilder)>()
    let mutable pendingSize = 0
    let mutable sender: (OutputNotification -> unit) option = None
    let mutable sequence = 0L

    /// Set when pending text is there to send.
    let ready = new AutoResetEvent(false)

    /// Set when the pending text is large enough to send without waiting for the interval.
    let full = new AutoResetEvent(false)

    /// Batches above this size go out without waiting for the interval.
    let eagerSize = 32 * 1024

    /// The largest text of one message. The sender waits for the window's reply to each
    /// message, so a smaller message lets the window take the text in smaller steps.
    let partSize = 64 * 1024

    /// Above this size, Write waits for the sender, so that a program that writes without end
    /// does not fill the memory.
    let limit = 1024 * 1024

    let take () =
        lock gate (fun () ->
            let batch = pending.ToArray()
            pending.Clear()
            pendingSize <- 0
            Monitor.PulseAll gate
            batch)

    let send () =
        // One sender at a time, so that batches go out in the order they were taken.
        lock sendGate (fun () ->
            match sender with
            | None -> ()
            | Some send ->
                for struct (stream, text) in take () do
                    let mutable start = 0

                    while start < text.Length do
                        let mutable length = min partSize (text.Length - start)

                        // Do not separate the two halves of a surrogate pair.
                        if start + length < text.Length && Char.IsHighSurrogate(text[start + length - 1]) then
                            length <- length - 1

                        try
                            sequence <- sequence + 1L
                            send { stream = stream; text = text.ToString(start, length); sequence = sequence }
                        with e ->
                            Log.exn "output" e

                        start <- start + length)

    let senderLoop () =
        while true do
            ready.WaitOne() |> ignore
            // Collect more text for one interval, unless there is already enough.
            full.WaitOne interval |> ignore

            try
                send ()
            with e ->
                Log.exn "output" e

    /// The sequence number of the last notification sent.
    member _.Sequence = lock sendGate (fun () -> sequence)

    member _.Write(stream: string, text: string) =
        if not (String.IsNullOrEmpty text) then
            lock gate (fun () ->
                let n = pending.Count

                if n > 0 && (let struct (s, _) = pending[n - 1] in s = stream) then
                    let struct (_, sb) = pending[n - 1]
                    sb.Append text |> ignore
                else
                    pending.Add(struct (stream, StringBuilder(text)))

                pendingSize <- pendingSize + text.Length
                ready.Set() |> ignore

                if pendingSize >= eagerSize then
                    full.Set() |> ignore

                // The sender itself, or Flush, must not wait for the sender: it would wait for good.
                // The short timeout lets an interrupt stop a write that waits.
                while pendingSize > limit && sender.IsSome && not (Monitor.IsEntered sendGate) do
                    Monitor.Wait(gate, 50) |> ignore)

    member _.Attach(notify: OutputNotification -> unit) =
        lock sendGate (fun () -> sender <- Some notify)
        Thread(senderLoop, Name = "FSI output", IsBackground = true).Start()
        // Text written before the sender was there.
        ready.Set() |> ignore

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

/// Console.In: a line at a time from the window. `readLine` returns null when the window has no
/// input to give: no cell runs (a background thread reads), or the input ended. That ends only
/// this read. The next read asks the window again: a later cell must get its input.
[<Sealed>]
type WindowReader(readLine: unit -> string) =
    inherit TextReader()
    let gate = obj ()
    let mutable line: string = null
    let mutable position = 0

    /// Makes sure there is unread text, asking the window for the next line when needed. False
    /// when the window gave no line.
    let fill () =
        if isNull line || position >= line.Length then
            match readLine () with
            | null ->
                line <- null
                position <- 0
                false
            | text ->
                line <- text + "\n"
                position <- 0
                true
        else
            true

    override _.Peek() =
        lock gate (fun () -> if fill () then int line[position] else -1)

    override _.Read() =
        lock gate (fun () ->
            if fill () then
                let c = line[position]
                position <- position + 1
                int c
            else
                -1)

    override _.ReadLine() =
        lock gate (fun () ->
            if fill () then
                let rest = line.Substring(position).TrimEnd('\n', '\r')
                line <- null
                position <- 0
                rest
            else
                null)

    override this.Read(buffer: char[], index: int, count: int) =
        lock gate (fun () ->
            if fill () then
                let n = min count (line.Length - position)
                line.CopyTo(position, buffer, index, n)
                position <- position + n
                n
            else
                0)
