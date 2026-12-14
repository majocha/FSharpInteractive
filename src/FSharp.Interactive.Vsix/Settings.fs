/// The options under Tools > Options > Languages > F# > F# Interactive (Modern) (registration.json).
module FSharp.Interactive.Settings

open System
open Microsoft.VisualStudio.Utilities.UnifiedSettings

[<Literal>]
let Category = "languages.fsharp.modernInteractive"

type SendWithoutSelection =
    | Block
    | Line

type Values =
    {
        /// Alt+Enter, Alt+', Ctrl+Alt+F and the old window's commands come to this window.
        ReplaceBuiltIn: bool
        /// More fsi.exe options, as on its command line.
        SessionArguments: string
        /// --debug+ --optimize-: breakpoints in scripts bind.
        ScriptDebugging: bool
        /// A script that runs when a session starts (--use).
        StartupScript: string
        SendWithoutSelection: SendWithoutSelection
        MoveCaretAfterSend: bool
        InlineResults: bool
        /// Enter runs input that looks complete; when off, only Ctrl+Enter runs.
        EnterRuns: bool
        ShowTimings: bool
        MaxOutputLines: int
        /// The transcript is saved with the solution and shows again when it opens.
        KeepTranscript: bool
        /// A second session process waits, so Reset is fast.
        FastReset: bool
        /// Reset asks first when the session has many values or values that took long to make.
        ConfirmReset: bool
        /// `// %%` lines start cells in .fsx files, with a bar of commands.
        ScriptCells: bool
        /// Ctrl+Enter and Shift+Enter run cells in .fsx files that have cells.
        ScriptCellKeys: bool
    }

let defaults =
    {
        ReplaceBuiltIn = true
        SessionArguments = ""
        ScriptDebugging = true
        StartupScript = ""
        SendWithoutSelection = Block
        MoveCaretAfterSend = true
        InlineResults = true
        EnterRuns = false
        ShowTimings = true
        MaxOutputLines = 5000
        KeepTranscript = true
        FastReset = true
        ConfirmReset = true
        ScriptCells = true
        ScriptCellKeys = true
    }

let mutable current = defaults

let private changed = Event<Values>()

/// Raised on the thread that reports the change.
[<CLIEvent>]
let Changed = changed.Publish

let key (name: string) = Category + "." + name

let private read (reader: ISettingsReader) =
    let get (name: string) (fallback: 'T) =
        try
            let result = reader.GetValue<'T>(key name, SettingReadOptions.RequireRegistration)
            if result.Outcome = SettingRetrievalOutcome.Success then result.Value else fallback
        with e ->
            Log.exn $"setting {name}" e
            fallback

    {
        ReplaceBuiltIn = get "replaceBuiltIn" defaults.ReplaceBuiltIn
        SessionArguments = get "sessionArguments" defaults.SessionArguments
        ScriptDebugging = get "scriptDebugging" defaults.ScriptDebugging
        StartupScript = get "startupScript" defaults.StartupScript
        SendWithoutSelection = (if get "sendWithoutSelection" "block" = "line" then Line else Block)
        MoveCaretAfterSend = get "moveCaretAfterSend" defaults.MoveCaretAfterSend
        InlineResults = get "inlineResults" defaults.InlineResults
        EnterRuns = get "enterRuns" defaults.EnterRuns
        ShowTimings = get "showTimings" defaults.ShowTimings
        MaxOutputLines = max 100 (int (get "maxOutputLines" (int64 defaults.MaxOutputLines)))
        KeepTranscript = get "keepTranscript" defaults.KeepTranscript
        FastReset = get "fastReset" defaults.FastReset
        ConfirmReset = get "confirmReset" defaults.ConfirmReset
        ScriptCells = get "scriptCells" defaults.ScriptCells
        ScriptCellKeys = get "scriptCellKeys" defaults.ScriptCellKeys
    }

let private names =
    [| "replaceBuiltIn"; "sessionArguments"; "scriptDebugging"; "startupScript"; "sendWithoutSelection"
       "moveCaretAfterSend"; "inlineResults"; "enterRuns"; "showTimings"; "maxOutputLines"; "keepTranscript"; "fastReset"; "confirmReset"
       "scriptCells"; "scriptCellKeys" |]

/// Reads the options and follows their changes. Returns the subscription.
let start (reader: ISettingsReader) : IDisposable =
    current <- read reader
    Log.write $"settings: {current}"

    reader.SubscribeToChanges(
        Action<SettingsUpdate>(fun _ ->
            current <- read reader
            Log.write $"settings changed: {current}"
            changed.Trigger current),
        names |> Array.map key
    )

/// Splits a command line as Windows does for argv: spaces separate, quotes group.
let splitArguments (line: string) =
    if String.IsNullOrWhiteSpace line then
        [||]
    else
        let args = Collections.Generic.List<string>()
        let sb = Text.StringBuilder()
        let mutable quoted = false
        let mutable any = false

        for c in line do
            match c with
            | '"' ->
                quoted <- not quoted
                any <- true
            | c when Char.IsWhiteSpace c && not quoted ->
                if any then
                    args.Add(sb.ToString())
                    sb.Clear() |> ignore
                    any <- false
            | c ->
                sb.Append c |> ignore
                any <- true

        if any then args.Add(sb.ToString())
        args.ToArray()
