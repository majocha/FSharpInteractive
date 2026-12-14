/// Cells in F# scripts. A line `// %%` starts a cell; the text after `%%` is the title of the
/// cell. This is the "percent" format of Jupytext and of VS Code, so a script with cells can
/// also become a notebook (`jupytext --to ipynb script.fsx`). The script stays plain F#.
module FSharp.Interactive.Logic.ScriptCells

open System

type ScriptCell =
    {
        /// The marker line (0-based), or -1 for the code before the first marker.
        Marker: int
        /// The first and the last line of the code (0-based), without the blank lines at the
        /// start and at the end. Last < First when the cell has no lines.
        First: int
        Last: int
        Title: string
    }

    /// The first line of the cell: its marker, or line 0.
    member c.Start = max 0 c.Marker

/// The title of a marker line, or None when the line is not a marker. `/// %%` (a documentation
/// comment) is not a marker.
let markerTitle (line: string) : string option =
    let t = line.TrimStart()

    if t.StartsWith("//", StringComparison.Ordinal) && not (t.StartsWith("///", StringComparison.Ordinal)) then
        let rest = t.Substring(2).TrimStart()

        if rest.StartsWith("%%", StringComparison.Ordinal) then Some(rest.Substring(2).Trim()) else None
    else
        None

let isMarker (line: string) = (markerTitle line).IsSome

let hasMarkers (lines: string[]) = lines |> Array.exists isMarker

/// A line that is not blank and not only a line comment.
let private isCode (line: string) =
    let t = line.Trim()
    t.Length > 0 && not (t.StartsWith("//", StringComparison.Ordinal))

/// The cell has code to run: not only blank lines and comments (a Jupytext "[markdown]" cell,
/// for example).
let hasCode (lines: string[]) (cell: ScriptCell) =
    cell.First <= cell.Last && Seq.exists (fun i -> isCode lines[i]) (seq { cell.First .. cell.Last })

/// The cells of a script, top to bottom. None when the script has no marker. The code before the
/// first marker is a cell when it has code.
let cells (lines: string[]) : ScriptCell list =
    let markers =
        [ for i in 0 .. lines.Length - 1 do
              match markerTitle lines[i] with
              | Some title -> i, title
              | None -> () ]

    if markers.IsEmpty then
        []
    else
        let starts = (if fst markers.Head > 0 then [ -1, "" ] else []) @ markers |> Array.ofList
        let isBlank i = String.IsNullOrWhiteSpace lines[i]

        // The first and the last line in first..last that are not empty.
        let rec down first last =
            if first <= last && isBlank first then down (first + 1) last else first

        let rec up first last =
            if last >= first && isBlank last then up first (last - 1) else last

        [ for k in 0 .. starts.Length - 1 do
              let marker, title = starts[k]
              let next = if k + 1 < starts.Length then fst starts[k + 1] else lines.Length
              let first = down (marker + 1) (next - 1)
              let last = up first (next - 1)
              let cell = { Marker = marker; First = first; Last = last; Title = title }

              if marker >= 0 || hasCode lines cell then
                  cell ]

/// The index of the cell that has the line, if any.
let at (cells: ScriptCell list) (line: int) : int option =
    cells |> List.tryFindIndexBack (fun c -> c.Start <= line)

/// The line for the caret after "run and go to the next cell": the first line of the next cell
/// that has code, or None when there is none.
let nextLine (lines: string[]) (cells: ScriptCell list) (index: int) : int option =
    cells
    |> List.indexed
    |> List.tryFind (fun (i, c) -> i > index && hasCode lines c)
    |> Option.map (fun (_, c) -> c.First)
