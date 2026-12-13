/// Find in the transcript: where a query is in the text, and which piece of the text an offset is in.
module FSharp.Interactive.Logic.TextSearch

open System

/// The start offsets of the matches of `query` in `text`, case ignored, without overlaps; at most `limit`.
let matches (limit: int) (query: string) (text: string) =
    if String.IsNullOrEmpty query || String.IsNullOrEmpty text then
        [||]
    else
        let found = ResizeArray()
        let mutable i = text.IndexOf(query, StringComparison.OrdinalIgnoreCase)

        while i >= 0 && found.Count < limit do
            found.Add i
            i <- if i + query.Length < text.Length then text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase) else -1

        found.ToArray()

/// The piece that contains `offset`: the last piece whose start is at or before it. `starts` is sorted.
/// Returns the piece's index and the offset in the piece; -1 when there is no such piece.
let locate (starts: int[]) (offset: int) =
    let i = Array.BinarySearch(starts, offset)
    let index = if i >= 0 then i else ~~~i - 1
    if index < 0 then struct (-1, 0) else struct (index, offset - starts[index])

/// The match after (`forward`) or before `current`, round the ends; 0 when there was none.
let step (count: int) (current: int) (forward: bool) =
    if count = 0 then -1
    elif current < 0 then (if forward then 0 else count - 1)
    elif forward then (current + 1) % count
    else (current - 1 + count) % count

/// The text that says where the current match is: "3 of 12", "No results".
let status (count: int) (current: int) (limit: int) =
    if count = 0 then "No results"
    else
        let total = if count >= limit then $"{count}+" else string count
        $"{current + 1} of {total}"
