/// The text F# Interactive prints for what code declared ("val x: int = 1", "type T = ..."), cut
/// into one item per declaration, and small text helpers for the window.
module FSharp.Interactive.Logic.Echo

open System
open System.Text.RegularExpressions

type EchoItem =
    {
        /// The item's text; continuation lines keep their indentation.
        Text: string
        /// The bound name for a `val` item, else null.
        ValueName: string
    }

let private valPattern = Regex(@"^val\s+(?:(?:mutable|inline|private|internal)\s+)*(``[^`]+``|[^\s:<(]+)", RegexOptions.Compiled)

/// `val it: unit = ()`: the code returned nothing. The window shows it dimmed, as the sign that the
/// code finished.
let isUnitIt (text: string) =
    text.Trim() = "val it: unit = ()"

/// `#r "nuget: ..."` makes FSI load a generated script: "[Loading ...\nuget\Cache\<hash>.fsx]" and
/// "module FSI_0002.<hash>". They are FSI's own, not the user's.
let private nugetNoise =
    Regex(@"^(\[Loading .*[\\/]nuget[\\/]Cache[\\/][0-9a-fA-F]{32,}\.fsx\]|module FSI_\d+\.[0-9a-fA-F]{32,})$", RegexOptions.Compiled)

let split (echo: string) : EchoItem list =
    if String.IsNullOrWhiteSpace echo then
        []
    else
        let lines = echo.Replace("\r\n", "\n").TrimEnd('\n').Split('\n')
        let items = Collections.Generic.List<string list>()

        for line in lines do
            if items.Count = 0 || (line.Length > 0 && not (Char.IsWhiteSpace line[0])) then
                items.Add [ line ]
            else
                items[items.Count - 1] <- line :: items[items.Count - 1]

        [
            for item in items do
                // Empty lines join the item before them: they are not part of it.
                let text = String.Join(Environment.NewLine, List.rev item |> List.map _.TrimEnd()).TrimEnd()

                if not (String.IsNullOrWhiteSpace text) && not (nugetNoise.IsMatch(text.Trim())) then
                    let m = valPattern.Match text
                    { Text = text; ValueName = (if m.Success then m.Groups[1].Value.Trim('`') else null) }
        ]

/// How the window shows an echo item.
type EchoKind =
    /// A declaration (`val x: int = 1`, `type T = ...`): colored as F#.
    | Code
    /// `#time` lines ("Real: ..."), FSI notes ("--> ...") and `val it: unit = ()`: dimmed.
    | Note
    /// Other text, as `#help` prints: plain, because colors would mark its words as keywords.
    | Prose

let private codePattern =
    Regex(@"^(\[<|(val|type|module|namespace|exception|and|member|static|abstract|override|new|inherit|interface)\b)", RegexOptions.Compiled)

let kind (text: string) =
    if isUnitIt text || text.StartsWith("-->", StringComparison.Ordinal) || text.StartsWith("Real: ", StringComparison.Ordinal) || text.StartsWith("[Loading ", StringComparison.Ordinal) then Note
    elif codePattern.IsMatch text then Code
    else Prose

/// "12 ms", "1.3 s", "2 min 5 s".
let elapsed (milliseconds: float) =
    if milliseconds < 1.0 then "<1 ms"
    elif milliseconds < 1000.0 then $"{int (Math.Round milliseconds)} ms"
    elif milliseconds < 60000.0 then (milliseconds / 1000.0).ToString("0.0", Globalization.CultureInfo.InvariantCulture) + " s"
    else
        let total = int (milliseconds / 1000.0)
        $"{total / 60} min {total % 60} s"

/// What a reset removes, when it is much: `cells` cells ran without errors in this session, for
/// `milliseconds` in all. None when there is little to lose.
let private loss (cells: int) (milliseconds: float) =
    if cells >= 10 || milliseconds >= 30000.0 then
        let what = if cells = 1 then "1 cell" else $"{cells} cells"

        Some(
            $"The session has the values of {what} that ran for {elapsed milliseconds} in all. "
            + "A reset removes these values. The transcript stays, and you can run its cells again."
        )
    else
        None

let private paragraphs (texts: string list) = String.Join(Environment.NewLine + Environment.NewLine, texts)

/// The question before a reset when the session has much to lose. None when there is little to lose.
let resetQuestion (cells: int) (milliseconds: float) =
    loss cells milliseconds |> Option.map (fun l -> paragraphs [ l; "Reset the session?" ])

/// The question before Clear removes `cells` cells with code that no script or notebook has.
let clearQuestion (cells: int) =
    let what = if cells = 1 then "1 cell that is" else $"{cells} cells that are"

    paragraphs
        [ $"The transcript has {what} not saved. Clear removes them from the window, and they do not come back. The session keeps its values."
          "To keep them, use Save as Script or Save as Notebook in the ⋯ menu first."
          "Clear the transcript?" ]

/// The question before the reset that attaching the debugger needs (the session runs optimized
/// code). None when there is little to lose.
let debugResetQuestion (cells: int) (milliseconds: float) =
    loss cells milliseconds
    |> Option.map (fun l ->
        paragraphs
            [ "The session runs optimized code. To attach the debugger, the session must start again with debug information on."
              l
              "Reset the session and attach the debugger?" ])

/// One frame of a .NET stack trace that names a source file.
type StackFrame = { Method: string; Path: string; Line: int }

let private frameLine =
    Regex(@"^\s*at (?<method>.+?) in (?<path>.+?):line (?<line>\d+)\s*$", RegexOptions.Compiled)

/// A method name as a person writes it: "Lib.divide", not "FSI_0003.Lib.divide(Int32 a, Int32 b)";
/// "(top level)" for the code of a submission itself.
let private methodName (name: string) =
    let name = match name.IndexOf '(' with -1 -> name | i -> name.Substring(0, i)

    if name.Contains "$FSI_" || name.Contains "<StartupCode$" then
        "(top level)"
    else
        Regex.Replace(name, @"^FSI_\d+\.", "")

/// The frames of a stack trace that name a source file, in order.
let stackFrames (text: string) =
    if String.IsNullOrEmpty text then
        []
    else
        [ for line in text.Replace("\r\n", "\n").Split('\n') do
              let m = frameLine.Match line

              if m.Success then
                  { Method = methodName m.Groups["method"].Value; Path = m.Groups["path"].Value.Trim(); Line = int m.Groups["line"].Value } ]

/// When a saved transcript was saved: "today at 09:41", "yesterday at 18:03", "on 12 Dec 2026 at 18:03".
let savedAt (now: DateTime) (saved: DateTime) =
    let time = saved.ToString("HH:mm", Globalization.CultureInfo.InvariantCulture)

    if saved.Date = now.Date then $"today at {time}"
    elif saved.Date = now.Date.AddDays -1.0 then $"yesterday at {time}"
    else
        let date = saved.ToString("d MMM yyyy", Globalization.CultureInfo.InvariantCulture)
        $"on {date} at {time}"

/// "Script.fsx:12" or "Script.fsx:12-18" (1-based lines).
let origin (path: string) (firstLine: int) (lastLine: int) =
    let name = IO.Path.GetFileName path
    if lastLine > firstLine then $"{name}:{firstLine}–{lastLine}" else $"{name}:{firstLine}"

/// The first line of `text`, shortened to `max` characters.
let summary (max: int) (text: string) =
    if String.IsNullOrEmpty text then
        ""
    else
        let line =
            let t = text.Replace("\r\n", "\n").Trim()
            let i = t.IndexOf '\n'
            if i >= 0 then t.Substring(0, i).TrimEnd() + " …" else t

        if line.Length > max then line.Substring(0, max - 1) + "…" else line

let private identifier = Regex(@"^[\p{L}_][\p{L}\p{Nd}_']*$", RegexOptions.Compiled)

/// "Copy as F#" of a value: a `let` binding that you can paste into code. `text` is the code of the
/// value. With an empty `typeName`, the binding has no type: give the type only when the code needs
/// it, because a type name can need an `open` (`DateTime`). A value text of more than one line goes on the lines after `=`, indented. A value without
/// a name (an element of a collection, "[0]") gives its text only.
let letBinding (name: string) (typeName: string) (text: string) =
    let text = (if isNull text then "" else text).Replace("\r\n", "\n").TrimEnd()

    if String.IsNullOrEmpty name || name.StartsWith "[" then
        text.Replace("\n", Environment.NewLine)
    else
        let name = if identifier.IsMatch name then name else $"``{name}``"
        let head = if String.IsNullOrWhiteSpace typeName then $"let {name} =" else $"let {name}: {typeName} ="

        if text.Contains "\n" then
            let lines = text.Split('\n') |> Array.map (fun l -> if l.Length = 0 then l else "    " + l)
            head + Environment.NewLine + String.Join(Environment.NewLine, lines)
        else
            head + " " + text

/// "Copy all as F#": a `let` binding for each (name, type, code, code needs the type) value. A value
/// without code (null),
/// for example an object, gets a comment in its place. A value of type unit (`it` after a
/// statement) gets nothing. When a binding has more than one line, an empty line separates the
/// bindings.
let letBindings (values: (string * string * string * bool) seq) =
    let bindings =
        [ for name, typeName, code, needsType in values do
            if typeName <> "unit" then
                if isNull code then
                    let typePart = if String.IsNullOrWhiteSpace typeName then "" else $": {typeName}"
                    $"// {name}{typePart} (no F# code for this value)"
                else
                    letBinding name (if needsType then typeName else "") code ]

    let separator =
        if bindings |> List.exists (fun b -> b.Contains Environment.NewLine) then Environment.NewLine + Environment.NewLine
        else Environment.NewLine

    String.Join(separator, bindings)
