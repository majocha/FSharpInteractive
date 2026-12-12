/// Inputs run before, for Up and Down in the input box. Up with typed text finds older inputs that
/// start with it (as PowerShell's history search does).
module FSharp.Interactive.Logic.History

open System
open System.Collections.Generic
open System.IO
open System.Text

type History(capacity: int) =
    let entries = List<string>()
    // Navigation: the index into entries (entries.Count = not navigating), and what was in the
    // input box before the first Up.
    let mutable position = -1
    let mutable draft = ""

    let matches (entry: string) = draft.Length = 0 || entry.StartsWith(draft, StringComparison.Ordinal)

    member _.Entries: IReadOnlyList<string> = entries

    member _.IsNavigating = position >= 0

    member _.Add(text: string) =
        position <- -1

        if not (String.IsNullOrWhiteSpace text) then
            let text = text.TrimEnd()
            entries.Remove text |> ignore
            entries.Add text

            if entries.Count > capacity then
                entries.RemoveAt 0

    /// The older entry, or None at the oldest. `current` is the input box text.
    member _.Previous(current: string) : string option =
        if position < 0 then
            draft <- if isNull current then "" else current
            position <- entries.Count

        let mutable i = position - 1

        while i >= 0 && not (matches entries[i] && entries[i] <> current) do
            i <- i - 1

        if i >= 0 then
            position <- i
            Some entries[i]
        else
            None

    /// The newer entry; past the newest, the text from before navigation started.
    member _.Next() : string option =
        if position < 0 then
            None
        else
            let mutable i = position + 1

            while i < entries.Count && not (matches entries[i]) do
                i <- i + 1

            if i < entries.Count then
                position <- i
                Some entries[i]
            else
                position <- -1
                Some draft

    /// The user typed: Up starts a new search from the newest entry.
    member _.StopNavigating() = position <- -1

    // One entry per line; backslash escapes for newlines and backslashes.
    static member Encode(text: string) =
        text.Replace("\\", "\\\\").Replace("\r\n", "\n").Replace("\n", "\\n")

    static member Decode(line: string) =
        let sb = StringBuilder(line.Length)
        let mutable i = 0

        while i < line.Length do
            if line[i] = '\\' && i + 1 < line.Length then
                sb.Append(if line[i + 1] = 'n' then '\n' else line[i + 1]) |> ignore
                i <- i + 2
            else
                sb.Append line[i] |> ignore
                i <- i + 1

        sb.ToString().Replace("\n", Environment.NewLine)

    member this.Save(path: string) =
        Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
        File.WriteAllLines(path, entries |> Seq.map History.Encode, UTF8Encoding(false))

    member this.Load(path: string) =
        if File.Exists path then
            entries.Clear()

            for line in File.ReadAllLines path do
                if line.Length > 0 then
                    entries.Add(History.Decode line)

            if entries.Count > capacity then
                entries.RemoveRange(0, entries.Count - capacity)
