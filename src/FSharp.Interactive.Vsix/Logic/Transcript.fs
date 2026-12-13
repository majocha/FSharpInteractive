/// The transcript as it is kept between Visual Studio sessions: the cells with their code, output,
/// results and links to the source, and the values that the user opened (their children, tables and
/// charts). A live value cannot go to a new process; "Run all again" makes the values again.
module FSharp.Interactive.Logic.Transcript

open System
open System.Collections.Generic
open System.IO

open Newtonsoft.Json

open FSharp.Interactive.Protocol

[<CLIMutable>]
type SavedOutput =
    {
        /// Text with SGR sequences (Terminal.TerminalText.Chunks).
        text: string
        error: bool
    }

[<CLIMutable>]
type SavedCell =
    {
        number: int
        code: string
        /// The file that the code came from; null for code typed in the window.
        path: string
        firstLine: int
        lastLine: int
        /// "Succeeded", "Failed" or "Cancelled".
        state: string
        started: DateTime
        output: SavedOutput[]
        /// Null when the cell has no result.
        result: ExecuteResult
        /// The values that the user opened, by handle.
        children: Dictionary<int, ValueInfo[]>
        tables: Dictionary<int, TableResult>
        charts: Dictionary<int, ChartResult>
        /// The pictures that were shown; large ones are not kept (maxImageBytes).
        images: Dictionary<int, ImageResult>
    }

[<CLIMutable>]
type SavedTranscript =
    {
        version: int
        saved: DateTime
        cells: SavedCell[]
        /// The window was in notebook mode. A transcript saved before notebook mode reads as false.
        notebook: bool
        /// The name of the session that the user gave; null for the default name.
        name: string
        /// More F# Interactive options of the session; null for none.
        options: string
        /// The scripts that run in this session; null for none.
        scripts: string[]
    }

let currentVersion = 1

/// The newest cells that are kept.
let maxCells = 300

/// The largest picture that is kept, in bytes of its file.
let maxImageBytes = 2 * 1024 * 1024

/// The last lines of console output of a cell that are kept.
let maxOutputLines = 2000

let private settings =
    JsonSerializerSettings(
        NullValueHandling = NullValueHandling.Ignore,
        DateTimeZoneHandling = DateTimeZoneHandling.RoundtripKind,
        FloatFormatHandling = FloatFormatHandling.String
    )

let serialize (transcript: SavedTranscript) =
    let cells =
        match transcript.cells with
        | null -> [||]
        | cells when cells.Length > maxCells -> cells[cells.Length - maxCells ..]
        | cells -> cells

    JsonConvert.SerializeObject({ transcript with version = currentVersion; cells = cells }, Formatting.None, settings)

/// None for text that is not a transcript of this version.
let deserialize (json: string) : SavedTranscript option =
    try
        match JsonConvert.DeserializeObject<SavedTranscript>(json, settings) with
        | t when not (isNull (box t)) && t.version = currentVersion && not (isNull t.cells) -> Some t
        | _ -> None
    with _ ->
        None

/// The file of a session (0 for the first window) for a solution: in its .vs folder, which source
/// control usually ignores. Without a solution: a file under %LOCALAPPDATA%.
let fileForSession (solutionFile: string) (localAppData: string) (session: int) =
    let name = if session = 0 then "transcript.json" else $"transcript-{session}.json"

    if String.IsNullOrEmpty solutionFile then
        Path.Combine(localAppData, "FSharpInteractive", name)
    else
        Path.Combine(Path.GetDirectoryName solutionFile, ".vs", Path.GetFileNameWithoutExtension solutionFile, "FSharpInteractive", name)

/// The file of the first session for a solution.
let fileFor (solutionFile: string) (localAppData: string) = fileForSession solutionFile localAppData 0

let private normalize (text: string) =
    text.Replace("\r\n", "\n").Trim()

/// The code is still at those lines (1-based) of the file: a link to it, and its debugging
/// information, are still correct.
let originMatches (fileText: string) (firstLine: int) (lastLine: int) (code: string) =
    let lines = fileText.Replace("\r\n", "\n").Split('\n')

    firstLine >= 1
    && lastLine >= firstLine
    && lastLine <= lines.Length
    && (String.Join("\n", lines[firstLine - 1 .. lastLine - 1]).Contains(normalize code))
