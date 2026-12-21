/// The transcript as a Jupyter notebook (.ipynb, nbformat 4.5) for the .NET F# kernel, which
/// Polyglot Notebooks and Jupyter open: the code of each cell with its output, result and error.
module FSharp.Interactive.Logic.Notebook

open System

open Newtonsoft.Json
open Newtonsoft.Json.Linq

type NotebookCell =
    {
        Number: int
        Code: string
        /// "Demo.fsx:12-18" when the code came from a file, else null.
        Origin: string
        /// Console output, plain text.
        Output: string
        /// What F# Interactive printed for the declarations ("val x: int = 1").
        Result: string
        /// The exception or the compiler errors: (name, message). None when the cell succeeded.
        Error: (string * string) option
    }

/// Text as Jupyter keeps it: one string per line, each with its "\n" except the last.
let private lines (text: string) =
    let parts = text.Replace("\r\n", "\n").Split('\n')
    JArray([| for i in 0 .. parts.Length - 1 -> JValue(if i < parts.Length - 1 then parts[i] + "\n" else parts[i]) |] |> Array.filter (fun v -> string v <> ""))

let private codeCell (cell: NotebookCell) =
    let source =
        match cell.Origin with
        | null -> cell.Code.TrimEnd()
        | origin -> $"// {origin}\n{cell.Code.TrimEnd()}"

    let outputs = JArray()

    if not (String.IsNullOrWhiteSpace cell.Output) then
        outputs.Add(JObject(JProperty("output_type", "stream"), JProperty("name", "stdout"), JProperty("text", lines (cell.Output.TrimEnd()))))

    if not (String.IsNullOrWhiteSpace cell.Result) then
        outputs.Add(
            JObject(
                JProperty("output_type", "execute_result"),
                JProperty("execution_count", cell.Number),
                JProperty("data", JObject(JProperty("text/plain", lines (cell.Result.TrimEnd())))),
                JProperty("metadata", JObject())
            )
        )

    match cell.Error with
    | Some(name, message) ->
        outputs.Add(
            JObject(
                JProperty("output_type", "error"),
                JProperty("ename", name),
                JProperty("evalue", message),
                JProperty("traceback", JArray([| JValue($"{name}: {message}") |]))
            )
        )
    | None -> ()

    JObject(
        JProperty("cell_type", "code"),
        JProperty("id", $"cell-{cell.Number}"),
        JProperty("execution_count", cell.Number),
        JProperty("metadata", JObject(JProperty("dotnet_interactive", JObject(JProperty("language", "fsharp"))), JProperty("polyglot_notebook", JObject(JProperty("kernelName", "fsharp"))))),
        JProperty("source", lines source),
        JProperty("outputs", outputs)
    )

/// The notebook's JSON: a title cell, then a code cell for each cell.
let write (title: string) (cells: NotebookCell seq) =
    let notebookCells = JArray()

    notebookCells.Add(
        JObject(JProperty("cell_type", "markdown"), JProperty("id", "title"), JProperty("metadata", JObject()), JProperty("source", lines $"# {title}"))
    )

    for cell in cells do
        notebookCells.Add(codeCell cell)

    let notebook =
        JObject(
            JProperty("cells", notebookCells),
            JProperty(
                "metadata",
                JObject(
                    JProperty("kernelspec", JObject(JProperty("display_name", ".NET (F#)"), JProperty("language", "F#"), JProperty("name", ".net-fsharp"))),
                    JProperty("language_info", JObject(JProperty("name", "F#"), JProperty("file_extension", ".fs"), JProperty("mimetype", "text/x-fsharp"), JProperty("pygments_lexer", "fsharp"))),
                    JProperty(
                        "polyglot_notebook",
                        JObject(JProperty("kernelInfo", JObject(JProperty("defaultKernelName", "fsharp"), JProperty("items", JArray(JObject(JProperty("name", "fsharp"), JProperty("aliases", JArray("f#", "fs"))))))))
                    )
                )
            ),
            JProperty("nbformat", 4),
            JProperty("nbformat_minor", 5)
        )

    notebook.ToString(Formatting.Indented)

/// Why the cells that wait in a run of more than one cell (for example Run to here) do not run, after
/// a cell of the run ended; None when they run. A Stop is for the whole run. It also ends the run when
/// it came too late for its cell, and the cell succeeded.
let whyRunEnds (failed: bool) (stopRequested: bool) : string option =
    if stopRequested then Some "Not run: the run was stopped."
    elif failed then Some "Not run: a cell above failed."
    else None

/// Notebook mode: which cells are stale. A cell is stale when a cell above it ran after it, so its
/// values can come from the state before that run. `runs` has each cell's run number, or -1 for a
/// cell that does not count (no code, not finished, from an earlier session): it is never stale.
let stale (runs: int[]) =
    let mutable highest = -1

    [|
        for r in runs ->
            let isStale = r >= 0 && highest > r

            if r > highest then
                highest <- r

            isStale
    |]
