/// Errors and warnings in the input box, from the session's check of the input as you type.
module FSharp.Interactive.Logic.Checking

open System

open FSharp.Interactive.Protocol

/// The diagnostics to mark: errors, then warnings. None while the input is unfinished: then F#
/// reports only that it is unfinished ("Incomplete structured construct"), which is no news.
let shown (text: string) (diagnostics: Diagnostic[]) =
    if isNull diagnostics || String.IsNullOrWhiteSpace text || not (Submission.isComplete text) then
        [||]
    else
        diagnostics
        |> Array.filter (fun d -> d.severity = Severity.Error || d.severity = Severity.Warning)
        |> Array.sortBy (fun d -> (if d.severity = Severity.Error then 0 else 1), d.startLine, d.startColumn)

/// The start and end offsets of a diagnostic in the text (its lines are 1-based, its columns
/// 0-based). At least one character, so that the squiggle shows.
let span (text: string) (d: Diagnostic) =
    let starts = ResizeArray [ 0 ]

    for i in 0 .. text.Length - 1 do
        if text[i] = '\n' then starts.Add(i + 1)

    let lineEnd line =
        let next = if line + 1 < starts.Count then starts[line + 1] - 1 else text.Length
        if next > starts[line] && next <= text.Length && next > 0 && text[next - 1] = '\r' then next - 1 else next

    let offset (line: int) (column: int) =
        if line > starts.Count then
            text.Length
        else
            let l = max 0 (line - 1)
            min (lineEnd l) (starts[l] + max 0 column)

    let first = offset d.startLine d.startColumn
    let last = max first (offset d.endLine d.endColumn)

    if last > first then struct (first, last)
    elif last < text.Length then struct (first, last + 1)
    elif first > 0 then struct (first - 1, first)
    else struct (0, 0)

let private code (d: Diagnostic) = if d.code > 0 then $"FS{d.code:D4}: " else ""

/// The text for a squiggle's tooltip: "FS0039: The value...", with all its lines.
let describe (d: Diagnostic) =
    code d + (if isNull d.message then "" else d.message.Replace("\r\n", "\n").TrimEnd())

/// The first line of a message, without the list of names that F# suggests after it.
let private firstLine (d: Diagnostic) =
    let message = if isNull d.message then "" else d.message.Replace("\r\n", "\n")
    let line = (message.Split('\n')).[0].Trim()
    let suggestions = line.IndexOf(" Maybe you want one of the following:", StringComparison.Ordinal)
    if suggestions > 0 then line.Substring(0, suggestions) else line

/// One line about the diagnostics, for the line below the input: the first one, and how many more.
let summary (diagnostics: Diagnostic[]) =
    match diagnostics with
    | [||] -> None
    | [| d |] -> Some((code d) + (firstLine d))
    | ds -> Some($"{code ds[0]}{firstLine ds[0]} (and {ds.Length - 1} more)")
