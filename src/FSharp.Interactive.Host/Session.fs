/// The F# Interactive session: an FsiEvaluationSession and the threads around it.
///
/// - Evaluation runs on one dedicated STA thread, in submission order. Each submission runs under
///   System.Runtime.ControlledExecution, so an interrupt can stop code that never returns, as the
///   F# Interactive console does (its own interrupt only works inside its console loop).
/// - Completion, Quick Info and diagnostics run on a second thread, against the session's current
///   state, so they answer while a submission runs.
/// - The compiler's colors of a submission come from a third thread, while the submission runs.
/// - Expanding values runs on a thread of its own per request, with a time limit: it reads values
///   the program already made, but a lazy seq or a property getter can run forever.
module internal FSharp.Interactive.Host.Session

open System
open System.Text.RegularExpressions
open System.Collections.Concurrent
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Reflection
open System.Runtime.InteropServices
open System.Threading
open System.Threading.Tasks
open System.Xml.Linq

open FSharp.Compiler.Diagnostics
open FSharp.Compiler.EditorServices
open FSharp.Compiler.Interactive.Shell
open FSharp.Compiler.Symbols
open FSharp.Compiler.Text
open FSharp.Compiler.Tokenization

open FSharp.Interactive.Protocol
open FSharp.Interactive.Host.ConsoleCapture

/// File name for code typed into the window: diagnostics in it point into the submission itself.
[<Literal>]
let InputFileName = "stdin.fsx"

let private verbatim (text: string) = "@\"" + text.Replace("\"", "\"\"") + "\""

let private normalize (code: string) = code.Replace("\r\n", "\n").Replace('\r', '\n')

let private packageSource =
    Regex(@"^(?<head>[ \t]*#i[ \t]+""nuget:[ \t]*)(?<source>[^""]+)(?<tail>"".*)$", RegexOptions.Multiline)

let private packageDirective =
    Regex(@"^[ \t]*#(r|reference|i)[ \t]+@?""(nuget|paket):.*$", RegexOptions.Multiline ||| RegexOptions.IgnoreCase)

/// The code without its package directives, which become empty lines. A check of `#r "nuget: ..."`
/// resolves the packages again, and that takes seconds.
let withoutPackageDirectives (code: string) = packageDirective.Replace(code, "")

/// `#i "nuget: ./packages"` with a relative folder: the dependency manager wants a URI or a full
/// path, so the folder becomes a full path from the given folder (the script's). Lines stay as they are.
let absolutePackageSources (directory: string) (code: string) =
    packageSource.Replace(
        code,
        MatchEvaluator(fun m ->
            let source = m.Groups["source"].Value.Trim()

            if Uri.IsWellFormedUriString(source, UriKind.Absolute) || Path.IsPathRooted source then
                m.Value
            else
                // Forward slashes: in the directive's string, "\t" would be a tab.
                let full = Path.GetFullPath(Path.Combine(directory, source)).Replace('\\', '/')
                m.Groups["head"].Value + full + m.Groups["tail"].Value)
    )

let private severity (s: FSharpDiagnosticSeverity) =
    match s with
    | FSharpDiagnosticSeverity.Error -> Severity.Error
    | FSharpDiagnosticSeverity.Warning -> Severity.Warning
    | _ -> Severity.Info

let toDiagnostic (d: FSharpDiagnostic) =
    {
        severity = severity d.Severity
        message = d.Message
        code = d.ErrorNumber
        fileName = d.FileName
        startLine = d.StartLine
        startColumn = d.StartColumn
        endLine = d.EndLine
        endColumn = d.EndColumn
    }

let private diagnostics (ds: FSharpDiagnostic seq) =
    ds
    |> Seq.filter (fun d -> d.Severity <> FSharpDiagnosticSeverity.Hidden)
    |> Seq.distinctBy (fun d -> d.ErrorNumber, d.Message, d.StartLine, d.StartColumn, d.FileName)
    |> Seq.map toDiagnostic
    |> Seq.toArray

let private stripReflection (e: exn) =
    let rec strip (e: exn) =
        match e with
        | :? TargetInvocationException as t when not (isNull t.InnerException) -> strip t.InnerException
        | :? AggregateException as a when a.InnerExceptions.Count = 1 -> strip a.InnerExceptions[0]
        | e -> e

    strip e

/// Protocol records travel as null when absent.
let inline private isMissing (value: 'T) = isNull (box value)

let private errorInfo (e: exn) =
    let e = stripReflection e

    {
        typeName = e.GetType().FullName
        message = e.Message
        text = (try e.ToString() with _ -> e.Message)
    }

//-------------------------------------------------------------------------------------------------
// XML documentation for Quick Info and completion details
//-------------------------------------------------------------------------------------------------

module private XmlDocs =
    // The XML text of each member, not its XElement: an XElement keeps its whole XDocument alive,
    // and the documentation files of the framework are large.
    let private files = ConcurrentDictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)

    let private load (xmlPath: string) =
        files.GetOrAdd(
            xmlPath,
            fun path ->
                let members = Dictionary<string, string>(StringComparer.Ordinal)

                try
                    if File.Exists path then
                        for m in XDocument.Load(path).Descendants(XName.Get "member") do
                            match m.Attribute(XName.Get "name") with
                            | null -> ()
                            | name -> members[name.Value] <- m.ToString(SaveOptions.DisableFormatting)
                with e ->
                    Log.exn $"loading {path}" e

                members
        )

    /// The summary of a documentation element as plain text: <see cref="T:System.String"/> as String.
    let private text (element: XElement) =
        let sb = Text.StringBuilder()

        let rec walk (node: XNode) =
            match node with
            | :? XText as t -> sb.Add(t.Value)
            | :? XElement as e ->
                match e.Name.LocalName with
                | "see"
                | "seealso" ->
                    let target =
                        [ "cref"; "langword"; "href" ]
                        |> List.tryPick (fun a -> match e.Attribute(XName.Get a) with null -> None | v -> Some v.Value)
                        |> Option.defaultValue ""

                    let shown =
                        if e.Nodes() |> Seq.isEmpty then
                            let t = if target.Length > 2 && target[1] = ':' then target.Substring 2 else target
                            let t = match t.IndexOf '(' with -1 -> t | i -> t.Substring(0, i)
                            t.Substring(t.LastIndexOf('.') + 1).Replace("`1", "").Replace("`2", "")
                        else
                            String.Concat(e.Nodes() |> Seq.map string)

                    sb.Add(shown)
                | "paramref"
                | "typeparamref" -> sb.Add(e.Attribute(XName.Get "name") |> Option.ofObj |> Option.map _.Value |> Option.defaultValue "")
                | "para"
                | "br" ->
                    sb.Add("\n")
                    for n in e.Nodes() do
                        walk n
                    sb.Add("\n")
                | _ ->
                    for n in e.Nodes() do
                        walk n
            | _ -> ()

        for n in element.Nodes() do
            walk n

        Text.RegularExpressions.Regex.Replace(sb.ToString(), @"[ \t]*\n[ \t]*", "\n").Trim()
        |> fun s -> Text.RegularExpressions.Regex.Replace(s, @"(?<!\n)\n(?!\n)", " ")

    let private summaryOf (element: XElement) =
        let part name =
            match element.Element(XName.Get name) with
            | null -> ""
            | e -> text e

        let summary = part "summary"
        let returns = part "returns"

        match summary, returns with
        | "", "" -> ""
        | s, "" -> s
        | "", r -> $"Returns: {r}"
        | s, r -> $"{s}\nReturns: {r}"

    let ofText (lines: string[]) =
        try
            let element = XElement.Parse("<doc>" + String.Join("\n", lines) + "</doc>")

            match element.Element(XName.Get "summary") with
            | null -> String.Join(" ", lines).Trim()
            | _ -> summaryOf element
        with _ ->
            String.Join(" ", lines).Trim()

    let ofFile (dll: string) (signature: string) =
        let candidates =
            [
                Path.ChangeExtension(dll, ".xml")
                // Reference packs keep the documentation next to the reference assembly; the
                // compiler may have resolved the implementation one.
                Path.Combine(Path.GetDirectoryName dll, "ref", Path.GetFileNameWithoutExtension dll + ".xml")
            ]

        candidates
        |> List.tryPick (fun path ->
            match (load path).TryGetValue signature with
            | true, xml -> Some(try summaryOf (XElement.Parse(xml, LoadOptions.PreserveWhitespace)) with _ -> "")
            | _ -> None)
        |> Option.defaultValue ""

let private documentation (doc: FSharpXmlDoc) =
    match doc with
    | FSharpXmlDoc.FromXmlText xml -> XmlDocs.ofText xml.UnprocessedLines
    | FSharpXmlDoc.FromXmlFile(dll, signature) -> XmlDocs.ofFile dll signature
    | FSharpXmlDoc.None -> ""

let private richText (text: RichText) = text.Text

/// A tooltip as (signature, documentation). Overloads beyond the first few are counted, not listed.
let private renderTip (ToolTipText elements) =
    let signatures = ResizeArray<string>()
    let docs = ResizeArray<string>()

    for element in elements do
        match element with
        | ToolTipElement.Group datas ->
            for data in datas |> List.truncate 4 do
                let main = richText data.MainDescription

                let mapping =
                    data.TypeMapping |> List.map richText |> List.filter (String.IsNullOrWhiteSpace >> not)

                signatures.Add(String.Join("\n", main :: mapping))

                match documentation data.XmlDoc with
                | "" -> ()
                | d when not (docs.Contains d) -> docs.Add d
                | _ -> ()

            if datas.Length > 4 then
                signatures.Add($"(+{datas.Length - 4} overloads)")
        | ToolTipElement.CompositionError e -> signatures.Add e
        | ToolTipElement.None -> ()

    String.Join("\n", signatures), String.Join("\n\n", docs |> Seq.truncate 1)

//-------------------------------------------------------------------------------------------------
// Completion kinds
//-------------------------------------------------------------------------------------------------

let private kindOf (glyph: FSharpGlyph) =
    match glyph with
    | FSharpGlyph.Class -> "type"
    | FSharpGlyph.Constant -> "constant"
    | FSharpGlyph.Delegate -> "delegate"
    | FSharpGlyph.Enum -> "enum"
    | FSharpGlyph.EnumMember -> "enumMember"
    | FSharpGlyph.Event -> "event"
    | FSharpGlyph.Exception -> "exception"
    | FSharpGlyph.Field -> "field"
    | FSharpGlyph.Interface -> "interface"
    | FSharpGlyph.Method
    | FSharpGlyph.OverridenMethod
    | FSharpGlyph.ExtensionMethod -> "method"
    | FSharpGlyph.Module -> "module"
    | FSharpGlyph.NameSpace -> "namespace"
    | FSharpGlyph.Property -> "property"
    | FSharpGlyph.Struct -> "struct"
    | FSharpGlyph.Typedef
    | FSharpGlyph.Type -> "type"
    | FSharpGlyph.Union -> "union"
    | FSharpGlyph.Variable -> "variable"
    | FSharpGlyph.TypeParameter -> "typeParameter"
    | FSharpGlyph.Error -> "other"

let private directives =
    [|
        "r", "Reference an assembly or a NuGet package: #r \"nuget: Package, 1.0\""
        "load", "Load and run a source file: #load \"file.fsx\""
        "I", "Add a folder to the search path for #r and #load"
        "time", "Show the time each submission takes: #time \"on\""
        "help", "Show help"
        "nowarn", "Turn off a warning: #nowarn \"40\""
        "warnon", "Turn on a warning"
        "i", "Add a NuGet package source: #i \"nuget: https://source\""
        "cd", "Change the folder for relative paths in #r and #load"
        "clear", "Clear the window"
        "quit", "End the session"
        "help", "Show help for directives and fsi"
    |]
    |> Array.distinctBy fst

//-------------------------------------------------------------------------------------------------
// The session
//-------------------------------------------------------------------------------------------------


/// #help ends with "See 'dotnet FSharp.Interactive.Host --help' for options": not something a user
/// of the window can run. The window has a setting for the options instead.
let private helpText (text: string) =
    Regex.Replace(
        text,
        @"See '[^'\r\n]*--help' for options",
        "Options: Tools > Options > Languages > F# > F# Interactive (Modern) > More F# Interactive options"
    )

type private Job = unit -> unit

/// A thread with a queue: jobs run one at a time, in order. An STA worker dispatches window
/// messages while it waits for the next job, so windows that a job shows stay alive.
[<Sealed>]
type private Worker(name: string, apartment: ApartmentState, stackSize: int) =
    let jobs = ConcurrentQueue<Job>()
    let added = new AutoResetEvent(false)

    let thread =
        Thread(
            (fun () ->
                while true do
                    match jobs.TryDequeue() with
                    | true, job ->
                        try
                            job ()
                        with e ->
                            Log.exn name e
                    | _ ->
                        if apartment = ApartmentState.STA then
                            Desktop.waitDispatching added
                        else
                            added.WaitOne() |> ignore),
            stackSize,
            Name = name,
            IsBackground = true
        )

    do
        if RuntimeInformation.IsOSPlatform OSPlatform.Windows then
            thread.SetApartmentState apartment

        thread.Start()

    /// Runs f after the jobs before it. A job whose token is cancelled when its turn comes does
    /// not run: the window asked for something else in the meantime.
    member _.Run(f: unit -> 'T, ?token: CancellationToken) : Task<'T> =
        let token = defaultArg token CancellationToken.None
        let completion = TaskCompletionSource<'T>(TaskCreationOptions.RunContinuationsAsynchronously)

        jobs.Enqueue(fun () ->
            if token.IsCancellationRequested then
                completion.TrySetCanceled token |> ignore
            else
                try
                    completion.TrySetResult(f ()) |> ignore
                with e ->
                    completion.TrySetException(stripReflection e) |> ignore)

        added.Set() |> ignore

        completion.Task

/// Signature help: the parameters of the call at the caret, as labels with the place of each
/// parameter in them.
module private Signatures =

    /// A label from its parts: the text before the parameters, the parameters with their
    /// separators, and the text after them.
    let private label (prefix: string) (parameters: (string * string * string) list) (suffix: string) =
        let sb = Text.StringBuilder(prefix)

        let placed =
            [|
                for before, name, text in parameters do
                    sb.Append(before: string) |> ignore
                    let start = sb.Length
                    sb.Append(text: string) |> ignore
                    { name = name; start = start; length = text.Length }
            |]

        sb.Append(suffix: string) |> ignore
        sb.ToString(), placed

    /// A method call with parentheses: all overloads. The active parameter is the number of
    /// arguments that end before the caret.
    let ofMethods
        (check: FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults)
        (lineAt: int -> string)
        (locations: ParameterLocations)
        (caret: Position)
        =
        let finish = locations.LongIdEndLocation
        let group = check.GetMethods(finish.Line, finish.Column, lineAt (finish.Line - 1), Some locations.LongId)

        if group.Methods.Length = 0 then
            Unchecked.defaultof<SignatureHelpResult>
        else
            let active =
                locations.TupleEndLocations
                |> Array.filter (fun e -> Position.posLt e caret)
                |> Array.length
                // The last end is the end of all the arguments.
                |> min (max 0 (locations.TupleEndLocations.Length - 1))

            let signatures =
                group.Methods
                |> Array.map (fun m ->
                    let parameters =
                        m.Parameters
                        |> Array.mapi (fun i p ->
                            (if i = 0 then "" else ", "), p.ParameterName, (richText p.Display).Replace("[<System.ParamArray>] ", "[<ParamArray>] "))
                        |> List.ofArray

                    // The compiler's text starts with ": ".
                    let returns = (richText m.ReturnTypeText).TrimStart(':', ' ')
                    let text, placed = label (group.MethodName + "(") parameters (if returns = "" then ")" else $") : {returns}")
                    { label = text; documentation = documentation m.XmlDoc; parameters = placed }, m)

            // The first overload with enough parameters for the arguments.
            let best =
                signatures
                |> Array.tryFindIndex (fun (_, m) -> m.HasParamArrayArg || m.Parameters.Length > active)
                |> Option.defaultValue 0

            let start = locations.OpenParenLocation

            {
                signatures = signatures |> Array.map fst
                activeSignature = best
                activeParameter = active
                line = start.Line - 1
                column = start.Column + 1
            }

    /// An F# function application without parentheses, for example `List.map f `: the curried
    /// parameters of the function. The active parameter is the number of arguments that end
    /// before the caret.
    let ofFunction
        (parse: FSharp.Compiler.CodeAnalysis.FSharpParseFileResults)
        (check: FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults)
        (lineAt: int -> string)
        (caret: Position)
        =
        // The function, and the arguments that the code already has. Without arguments
        // (`List.map `), the name before the caret.
        let applied =
            match parse.TryRangeOfFunctionOrMethodBeingApplied caret with
            | Some range ->
                // The parser finds the arguments from the start of the function's name.
                let arguments =
                    parse.GetAllArgumentsForFunctionApplicationAtPosition range.Start
                    |> Option.defaultValue []

                Some(range, arguments |> List.filter (fun r -> Position.posLt r.End caret) |> List.length)
            | None ->
                let text = lineAt (caret.Line - 1)
                let before = text.Substring(0, min caret.Column text.Length)

                if before.Length > 0 && Char.IsWhiteSpace before[before.Length - 1] then
                    let trimmed = before.TrimEnd()

                    match QuickParse.GetCompleteIdentifierIsland false text (trimmed.Length - 1) with
                    | Some(island, endColumn, _) when endColumn = trimmed.Length && island.Length > 0 ->
                        let range = Range.mkRange "" (Position.mkPos caret.Line (endColumn - island.Length)) (Position.mkPos caret.Line endColumn)
                        Some(range, 0)
                    | _ -> None
                else
                    None

        match applied with
        | None -> Unchecked.defaultof<SignatureHelpResult>
        | Some(range, active) ->
            let lineText = lineAt (range.EndLine - 1)
            let name = lineText.Substring(range.StartColumn, max 0 (min lineText.Length range.EndColumn - range.StartColumn))
            let names = name.Split('.') |> Array.map (fun n -> n.Trim('`')) |> Array.filter (String.IsNullOrEmpty >> not) |> List.ofArray

            match check.GetSymbolUseAtLocation(range.EndLine, range.EndColumn, lineText, names) with
            | Some use' when use'.IsFromUse ->
                match use'.Symbol with
                | :? FSharpMemberOrFunctionOrValue as f when not f.IsMember && f.CurriedParameterGroups.Count > 0 && active < f.CurriedParameterGroups.Count ->
                    let format (t: FSharpType) = t.Format use'.DisplayContext

                    let groupText (group: IList<FSharpParameter>) =
                        let one (p: FSharpParameter) =
                            match p.Name with
                            | Some n -> $"{n}: {format p.Type}"
                            | None -> format p.Type

                        match List.ofSeq group with
                        | [ p ] when p.Type.HasTypeDefinition && p.Type.TypeDefinition.DisplayName = "unit" && p.Name.IsNone -> "()"
                        | [ p ] -> $"({one p})"
                        | ps -> "(" + String.Join(", ", ps |> List.map one) + ")"

                    let groupName (group: IList<FSharpParameter>) =
                        group |> Seq.choose _.Name |> String.concat ", "

                    let parameters =
                        f.CurriedParameterGroups
                        |> Seq.map (fun g -> " ", groupName g, groupText g)
                        |> List.ofSeq

                    let text, placed = label f.DisplayName parameters $" : {format f.ReturnParameter.Type}"

                    {
                        signatures = [| { label = text; documentation = documentation f.XmlDoc; parameters = placed } |]
                        activeSignature = 0
                        activeParameter = active
                        line = range.EndLine - 1
                        column = range.EndColumn
                    }
                | _ -> Unchecked.defaultof<SignatureHelpResult>
            | _ -> Unchecked.defaultof<SignatureHelpResult>

/// Longer code gets no compiler colors: its check would delay the result, and its colors would
/// make the result and the saved transcript large.
let maxColoredCode = 50_000

/// How long a submission waits for the check of its colors to start, in milliseconds. The check
/// starts at once, unless the check of earlier code still runs.
let private colorStartWait = 100

/// How long the result waits for the colors after the run, in milliseconds.
let private colorEndWait = 2000

/// How long the window waits for a value's rows, table, chart or the variables list.
let userCodeTimeout = 5000

/// Runs f on a thread of its own and stops it after `timeoutMs`. Expanding a value runs user code
/// (MoveNext of a lazy seq, property getters) that may never return: without a limit, each try
/// keeps a thread busy for good. ControlledExecution stops it, as Interrupt does for a submission.
/// A timeout gives onTimeout (), which runs after f has stopped.
let runUserCode (timeoutMs: int) (onTimeout: unit -> 'T) (f: unit -> 'T) : Task<'T> =
    let completion = TaskCompletionSource<'T>(TaskCreationOptions.RunContinuationsAsynchronously)

    let run () =
        use cancellation = new CancellationTokenSource(timeoutMs)
        let result = ref Unchecked.defaultof<'T>

        try
            System.Runtime.ControlledExecution.Run((fun () -> result.Value <- f ()), cancellation.Token)
            completion.TrySetResult result.Value |> ignore
        with
        | _ when cancellation.IsCancellationRequested -> completion.TrySetResult(onTimeout ()) |> ignore
        | e -> completion.TrySetException(stripReflection e) |> ignore

    Thread(run, 16 * 1024 * 1024, Name = "FSI values", IsBackground = true).Start()
    completion.Task

/// The row that takes the place of rows that took too long.
let private timedOutRow =
    {
        name = "…"
        typeName = ""
        text = $"<timed out after {userCodeTimeout / 1000} s>"
        handle = 0
        kind = "exception"
        count = -1
        tabular = false
        chartable = false
        image = false
        code = null
        codeNeedsType = false
    }

/// Startup files the window passes as --use: or --load:, which a hosted session does not run itself.
let private splitStartupFiles (args: string[]) =
    let isStartup (a: string) =
        a.StartsWith("--use:", StringComparison.OrdinalIgnoreCase)
        || a.StartsWith("--load:", StringComparison.OrdinalIgnoreCase)

    let files =
        args
        |> Array.filter isStartup
        |> Array.map (fun a ->
            let i = a.IndexOf ':'
            let kind = a.Substring(2, i - 2).ToLowerInvariant()
            kind, a.Substring(i + 1).Trim('"'))

    files, args |> Array.filter (isStartup >> not)

/// Cancels the asyncs that use the default token. ControlledExecution stops only the evaluation
/// thread, and an async that the code started (Async.RunSynchronously, Async.Start) runs on the
/// thread pool.
///
/// The cancellation runs code of the user (`finally`, Async.OnCancel), which can take long or never
/// end. So it has its own thread, and the caller does not wait for that code. The caller waits only
/// until the default token is a new one: the asyncs of the next submission must not get the
/// cancellation.
let private cancelAsyncs () =
    let before = Async.DefaultCancellationToken

    let thread =
        Thread(
            (fun () -> try Async.CancelDefaultToken() with e -> Log.exn "cancel asyncs" e),
            Name = "FSI cancel asyncs",
            IsBackground = true
        )

    thread.Start()
    SpinWait.SpinUntil((fun () -> Async.DefaultCancellationToken <> before), 1000) |> ignore

[<Sealed>]
type HostSession(arguments: string[], output: OutputChannel) =
    let evaluation = Worker("FSI evaluation", ApartmentState.STA, 64 * 1024 * 1024)
    let service = Worker("FSI language service", ApartmentState.MTA, 16 * 1024 * 1024)
    // The colors of a submission, while it runs. Not the language service thread: a completion
    // there can come first, and the check must start before the code runs.
    let colorer = Worker("FSI colors", ApartmentState.MTA, 16 * 1024 * 1024)
    let registry = Values.Registry()
    let echo = new EchoWriter()
    let echoErrors = new EchoWriter()
    let collected = ResizeArray<ValueInfo>()
    let interruptGate = obj ()
    let mutable current: CancellationTokenSource = null
    // Submissions that Execute accepted and that did not finish yet, and an interrupt that came
    // before the code of the submission started. Both are under interruptGate.
    let mutable submissions = 0
    let mutable interruptPending = false
    let mutable session: FsiEvaluationSession = Unchecked.defaultof<_>
    let mutable lastCompletions: struct (int * DeclarationListItem[]) = struct (0, [||])
    let mutable nextListId = 0
    let startupFiles, sessionArguments = splitStartupFiles arguments

    let isUserBinding (evaluation: EvaluationEventArgs) =
        match evaluation.Symbol with
        | :? FSharpMemberOrFunctionOrValue as value -> not value.IsCompilerGenerated
        | _ -> true

    let formatType (fsharpType: FSharpType) (context: FSharpDisplayContext) (fallback: Type) =
        try
            fsharpType.Format(context.WithShortTypeNames true)
        with _ ->
            TypeNames.format fallback

    let create () =
        let watch = Stopwatch.StartNew()
        let config = FsiEvaluationSession.GetDefaultConfiguration(FSharp.Compiler.Interactive.Settings.fsi, true)

        config.OnEvaluation.Add(fun e ->
            match e.FsiValue with
            | Some value when isUserBinding e ->
                let typeName = formatType value.FSharpType e.SymbolUse.DisplayContext value.ReflectionType
                lock collected (fun () -> collected.Add(Values.describeResult registry e.Name value.ReflectionValue value.ReflectionType typeName))
            | _ -> ())

        // --noninteractive: the session does not wrap evaluation in ControlledExecution itself,
        // which this host does, and which cannot be nested.
        let argv =
            [| "fsi.exe"; "--noninteractive"; "--nologo"; "--gui-"
               // WinForms and WPF: the .NET and Windows Desktop references.
               yield! Desktop.sessionOptions ()
               yield! sessionArguments |]

        Log.write $"""creating session: {String.Join(" ", argv)}"""
        session <- FsiEvaluationSession.Create(config, argv, new StringReader(""), echo, echoErrors, collectible = false)

        // The first submission compiles a lot of the compiler; do it now rather than on the user's.
        session.EvalInteractionNonThrowing("do ()", InputFileName) |> ignore
        echo.Take() |> ignore

        let startupDiagnostics = ResizeArray<Diagnostic>()

        for kind, file in startupFiles do
            let code =
                if kind = "use" then
                    try File.ReadAllText file with e -> $"printfn \"%%s\" {verbatim e.Message}"
                else
                    $"#load {verbatim file}"

            let _, ds = session.EvalInteractionNonThrowing(code, file)
            startupDiagnostics.AddRange(diagnostics ds)

        output.Flush()
        let startupOutput = echo.Take() + echoErrors.Take()
        lock collected collected.Clear
        Log.write $"session ready in {watch.ElapsedMilliseconds} ms"
        watch.Elapsed.TotalMilliseconds, startupOutput, startupDiagnostics.ToArray()

    let ready = evaluation.Run create

    // Warm the language service up too: the first completion list otherwise takes seconds.
    do
        task {
            try
                let! _ = ready

                do!
                    service.Run(fun () ->
                        let parse, check, _ = session.ParseAndCheckInteraction("List.ma")
                        check.GetDeclarationListInfo(Some parse, 1, "List.ma", QuickParse.GetPartialLongNameEx("List.ma", 6)) |> ignore)
            with e ->
                Log.exn "warm-up" e
        }
        |> ignore

    /// Runs on the language service thread once the session exists, unless the token is
    /// cancelled before the job starts.
    let onService (token: CancellationToken option) (f: unit -> 'T) =
        service.Run(
            (fun () ->
                ready.Wait()
                f ()),
            defaultArg token CancellationToken.None
        )

    let samePath (a: string) (b: string) =
        String.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)

    /// The compiler's colors of the names in checked code, one line each.
    let nameColors (check: FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults) =
        check.GetSemanticClassification None
        |> Array.choose (fun item ->
            let r = item.Range

            match item.Type with
            // Plain names keep the color of the text.
            | SemanticClassificationType.Plaintext
            | SemanticClassificationType.Value -> None
            | kind when r.StartLine = r.EndLine && r.EndColumn > r.StartColumn ->
                Some { line = r.StartLine; startColumn = r.StartColumn; endColumn = r.EndColumn; kind = string kind }
            | _ -> None)

    let colorsOf (code: string) =
        try
            let watch = Stopwatch.StartNew()
            let _, check, _ = session.ParseAndCheckInteraction(withoutPackageDirectives (normalize code))

            if watch.ElapsedMilliseconds > 500L then
                Log.write $"colors: the check took {watch.ElapsedMilliseconds} ms"

            nameColors check
        with e ->
            Log.exn "colors" e
            null

    /// Starts the check for the compiler's colors of code that is about to run, and returns when
    /// the check has started. The colors must come from the session as it is before the run: after
    /// the run, the check would see the names that the code itself declares. The check reads the
    /// session's state when it starts, and the session changes its state only after the code ran,
    /// so the code runs while the check goes on.
    let startColors (code: string) : Task<ColorSpan[]> =
        if code.Length > maxColoredCode then
            Task.FromResult null
        else
            // 0: waits, 1: started, 2: too late (the check of earlier code still ran).
            let turn = ref 0
            let started = new ManualResetEventSlim()

            let colors =
                colorer.Run(fun () ->
                    if Interlocked.CompareExchange(&turn.contents, 1, 0) = 0 then
                        started.Set()
                        colorsOf code
                    else
                        null)

            if not (started.Wait colorStartWait) && Interlocked.CompareExchange(&turn.contents, 2, 0) = 0 then
                Log.write "colors: the check of earlier code still runs; this code gets no colors"

            colors

    /// The colors when the check ends soon after the run; else null.
    let colorsAfterRun (colors: Task<ColorSpan[]>) =
        try
            if colors.Wait colorEndWait then colors.Result else null
        with e ->
            Log.exn "colors" e
            null

    let execute (request: ExecuteRequest) =
        let watch = Stopwatch.StartNew()
        echo.Take() |> ignore
        echoErrors.Take() |> ignore
        lock collected collected.Clear

        // Relative #load, #r and file paths resolve against the script's folder, as when it runs.
        if not (String.IsNullOrWhiteSpace request.directory) && Directory.Exists request.directory then
            if not (samePath request.directory (Directory.GetCurrentDirectory())) then
                try
                    Directory.SetCurrentDirectory request.directory
                with e ->
                    Log.exn "cd" e

            session.EvalInteractionNonThrowing($"#silentCd {verbatim request.directory}", InputFileName) |> ignore
            echo.Take() |> ignore

        let hasSource = not (String.IsNullOrEmpty request.sourcePath) && request.startLine > 0

        let text =
            String.Join(
                "\n",
                [
                    if request.debugBreak then "#dbgbreak"
                    if hasSource then $"# {request.startLine} {verbatim request.sourcePath}"
                    absolutePackageSources (Directory.GetCurrentDirectory()) request.code
                ]
            )

        let scriptName = if hasSource then request.sourcePath else InputFileName
        let colors = startColors request.code
        let cancellation = new CancellationTokenSource()

        lock interruptGate (fun () ->
            current <- cancellation

            // The interrupt came while the submission waited or changed the folder: the code
            // does not start.
            if interruptPending then
                interruptPending <- false
                cancellation.Cancel())

        let mutable outcome: Choice<FsiValue option, exn> * FSharpDiagnostic[] = Choice1Of2 None, [||]
        let mutable cancelled = false

        try
            try
                cancellation.Token.ThrowIfCancellationRequested()

                System.Runtime.ControlledExecution.Run(
                    (fun () -> outcome <- session.EvalInteractionNonThrowing(text, scriptName, cancellation.Token)),
                    cancellation.Token
                )
            with
            | :? OperationCanceledException
            | :? ThreadInterruptedException -> cancelled <- true
            | e when cancellation.IsCancellationRequested -> cancelled <- true
        finally
            lock interruptGate (fun () -> current <- null)
            cancellation.Dispose()

        output.Flush()
        let result, ds = outcome
        let ds = diagnostics ds
        let hasErrors = ds |> Array.exists (fun d -> d.severity = Severity.Error)

        let error =
            match result with
            | Choice2Of2 e when not hasErrors && not cancelled ->
                match stripReflection e with
                | :? OperationCanceledException -> Unchecked.defaultof<ErrorInfo>
                | :? FsiCompilationException -> Unchecked.defaultof<ErrorInfo>
                | e -> errorInfo e
            | _ -> Unchecked.defaultof<ErrorInfo>

        let cancelled = cancelled || (match result with Choice2Of2 e -> (stripReflection e :? OperationCanceledException) | _ -> false)

        // Text F# Interactive printed to its error stream, other than diagnostics it also returned,
        // goes to the window's error output.
        match echoErrors.Take() with
        | "" -> ()
        | text when ds.Length = 0 && isMissing error -> output.Write("err", text)
        | _ -> ()

        output.Flush()

        let values = lock collected (fun () -> collected.ToArray())

        {
            success = not hasErrors && isMissing error && not cancelled
            cancelled = cancelled
            diagnostics = ds
            error = error
            echo = helpText (echo.Take())
            values = values
            elapsedMilliseconds = watch.Elapsed.TotalMilliseconds
            workingDirectory = Directory.GetCurrentDirectory()
            outputSequence = output.Sequence
            colors = colorsAfterRun colors
        }

    let lines (code: string) = (normalize code).Split('\n')

    let lineAt (code: string) (line: int) =
        let all = lines code
        if line >= 0 && line < all.Length then all[line] else ""

    member _.Ready = ready

    member _.Initialize() : Task<InitializeResult> =
        task {
            let! elapsed, startupOutput, startupDiagnostics = ready
            let compiler = typeof<FsiEvaluationSession>.Assembly

            let version =
                match compiler.GetCustomAttribute<AssemblyInformationalVersionAttribute>() with
                | null -> string (compiler.GetName().Version)
                | a -> a.InformationalVersion.Split('+')[0]

            let core = typeof<list<int>>.Assembly.GetName().Version

            return
                {
                    processId = Environment.ProcessId
                    runtime = RuntimeInformation.FrameworkDescription
                    architecture = string RuntimeInformation.ProcessArchitecture
                    compilerVersion = version
                    languageVersion = $"{core.Major}.{core.Minor}"
                    fsharpCoreVersion = string core
                    workingDirectory = Directory.GetCurrentDirectory()
                    startupMilliseconds = elapsed
                    startupOutput = startupOutput
                    startupDiagnostics = startupDiagnostics
                }
        }

    member _.Execute(request: ExecuteRequest) : Task<ExecuteResult> =
        if isNull request.code then
            invalidArg "code" "'code' is required."

        lock interruptGate (fun () -> submissions <- submissions + 1)

        // Jobs run in order and the session's creation was the first, so this runs after it; if
        // creation failed, the submission fails with the same error.
        evaluation.Run(fun () ->
            try
                if ready.IsFaulted then raise (stripReflection ready.Exception)
                execute request
            finally
                lock interruptGate (fun () ->
                    submissions <- submissions - 1
                    // An interrupt after the code ended is not for the next submission.
                    interruptPending <- false))

    /// Stops the submission that is running, or keeps the interrupt for a submission that did not
    /// start its code yet; false when there is none.
    member _.Interrupt() : InterruptResult =
        lock interruptGate (fun () ->
            match current with
            | null when submissions > 0 ->
                interruptPending <- true
                { interrupted = true }
            | null -> { interrupted = false }
            | cancellation ->
                try cancellation.Cancel() with e -> Log.exn "interrupt" e
                cancelAsyncs ()
                { interrupted = true })

    member _.Complete(position: TextPosition, ?token: CancellationToken) : Task<CompletionList> =
        onService token (fun () ->
            let lineText = lineAt position.code position.line
            let before = lineText.Substring(0, min position.column lineText.Length)

            if before.TrimStart().StartsWith("#", StringComparison.Ordinal) && not (before.Contains " ") then
                {
                    listId = 0
                    items = directives |> Array.mapi (fun i (name, _) -> { label = "#" + name; insertText = "#" + name; kind = "keyword"; index = -1 - i })
                }
            else
                let parse, check, _ = session.ParseAndCheckInteraction(normalize position.code)
                let partial = QuickParse.GetPartialLongNameEx(lineText, position.column - 1)
                let decls = check.GetDeclarationListInfo(Some parse, position.line + 1, lineText, partial)
                nextListId <- nextListId + 1
                lastCompletions <- struct (nextListId, decls.Items)

                let items =
                    decls.Items
                    |> Array.mapi (fun i item ->
                        {
                            label = item.NameInList
                            insertText = item.NameInCode
                            kind = kindOf item.Glyph
                            index = i
                        })

                let keywords =
                    if partial.QualifyingIdents.IsEmpty && not decls.IsForType then
                        FSharpKeywords.KeywordsWithDescription
                        |> List.filter (fun (k, _) -> Char.IsLetter k[0])
                        |> List.mapi (fun i (k, _) -> { label = k; insertText = k; kind = "keyword"; index = -1000 - i })
                        |> List.toArray
                    else
                        [||]

                let known = HashSet(items |> Seq.map _.label)
                { listId = nextListId; items = Array.append items (keywords |> Array.filter (fun k -> not (known.Contains k.label))) })

    member _.CompletionDetail(request: CompletionDetailRequest, ?token: CancellationToken) : Task<QuickInfoResult> =
        onService token (fun () ->
            let tip signature documentation =
                { signature = signature; documentation = documentation; startColumn = 0; endColumn = 0 }

            match request.index with
            | i when i <= -1000 ->
                let keyword, description = FSharpKeywords.KeywordsWithDescription |> List.filter (fun (k, _) -> Char.IsLetter k[0]) |> List.item (-1000 - i)
                tip keyword description
            | i when i < 0 ->
                let name, description = directives[-1 - i]
                tip ("#" + name) description
            | i ->
                let struct (listId, items) = lastCompletions

                if listId = request.listId && i < items.Length then
                    let signature, doc = renderTip items[i].Description
                    tip signature doc
                else
                    tip "" "")

    member _.QuickInfo(position: TextPosition, ?token: CancellationToken) : Task<QuickInfoResult> =
        onService token (fun () ->
            let lineText = lineAt position.code position.line

            match QuickParse.GetCompleteIdentifierIsland false lineText position.column with
            | None -> Unchecked.defaultof<QuickInfoResult>
            | Some(island, endColumn, _) ->
                let _, check, _ = session.ParseAndCheckInteraction(normalize position.code)

                let names =
                    island.Split('.') |> Array.map (fun n -> n.Trim('`')) |> Array.filter (String.IsNullOrEmpty >> not) |> List.ofArray

                let signature, doc =
                    match renderTip (check.GetToolTip(position.line + 1, endColumn, lineText, names, FSharpTokenTag.Identifier)) with
                    | "", _ when FSharpKeywords.KeywordNames |> List.contains island -> renderTip (check.GetKeywordTooltip [ island ])
                    | tip -> tip

                if String.IsNullOrWhiteSpace signature then
                    Unchecked.defaultof<QuickInfoResult>
                else
                    {
                        signature = signature
                        documentation = doc
                        // Only the identifier under the mouse, not the names that qualify it.
                        startColumn = max 0 (endColumn - (island.Split('.') |> Array.last).Length)
                        endColumn = endColumn
                    })

    /// The signatures of the method or function whose arguments the caret is in. A method call with
    /// parentheses gives its overloads; an F# function application gives its curried parameters.
    /// Null when the caret is not in arguments.
    member _.SignatureHelp(position: TextPosition, ?token: CancellationToken) : Task<SignatureHelpResult> =
        onService token (fun () ->
            let caret = Position.mkPos (position.line + 1) position.column

            let methods (code: string) =
                let parse, check, _ = session.ParseAndCheckInteraction(normalize code)

                match parse.FindParameterLocations caret with
                | Some locations when not locations.LongId.IsEmpty && Position.posGt caret locations.OpenParenLocation ->
                    Some(Signatures.ofMethods check (lineAt code) locations caret)
                | _ -> None

            // `String.Join(` with no argument and no closing parenthesis is not a call for the
            // parser yet: with a ")" at the caret, it is.
            let withParen () =
                let all = lines position.code

                if position.line < all.Length && position.column <= all[position.line].Length then
                    let line = all[position.line]
                    all[position.line] <- line.Substring(0, position.column) + ")" + line.Substring position.column
                    methods (String.Join("\n", all))
                else
                    None

            match methods position.code |> Option.orElseWith withParen with
            | Some result -> result
            | None ->
                let parse, check, _ = session.ParseAndCheckInteraction(normalize position.code)
                Signatures.ofFunction parse check (lineAt position.code) caret)

    /// The input box's errors and the colors of its names, from one check.
    member _.Check(code: string, ?token: CancellationToken) : Task<CheckResult> =
        onService token (fun () ->
            let parse, check, _ = session.ParseAndCheckInteraction(normalize code)

            {
                diagnostics = diagnostics (Seq.append parse.Diagnostics check.Diagnostics)
                colors =
                    if code.Length > maxColoredCode then
                        null
                    else
                        try nameColors check with e -> Log.exn "input colors" e; null
            })

    member _.Expand(handle: int) : Task<ValueInfo[]> =
        runUserCode userCodeTimeout (fun () -> [| timedOutRow |]) (fun () ->
            match registry.TryGet handle with
            | ValueSome(struct (value, t)) -> Values.children registry value t
            | ValueNone -> [||])

    member _.Table(handle: int) : Task<TableResult> =
        runUserCode userCodeTimeout (fun () -> { columns = [| "Value" |]; rows = [| [| timedOutRow.text |] |]; total = -1 }) (fun () ->
            match registry.TryGet handle with
            | ValueSome(struct (value, t)) -> Values.table value t 1000
            | ValueNone -> { columns = [||]; rows = [||]; total = 0 })

    member _.Chart(handle: int) : Task<ChartResult> =
        runUserCode userCodeTimeout (fun () -> { ys = [||]; xs = null; total = -1 }) (fun () ->
            match registry.TryGet handle with
            | ValueSome(struct (value, t)) -> Values.chart value t 10000
            | ValueNone -> { ys = [||]; xs = null; total = 0 })

    member _.Image(handle: int) : Task<ImageResult> =
        Task.Run(fun () ->
            match registry.TryGet handle with
            | ValueSome(struct (value, _)) -> Values.image value
            | ValueNone -> Unchecked.defaultof<_>)

    member _.Variables() : Task<ValueInfo[]> =
        task {
            let! _ = ready
            let bound = session.GetBoundValues() |> List.toArray
            // Filled in order: on a timeout, the values described so far are still shown.
            let described: ValueInfo[] = Array.zeroCreate bound.Length

            let finish (rows: ValueInfo seq) =
                rows |> Seq.sortBy (fun v -> if v.name = "it" then 1 else 0) |> Seq.toArray

            return!
                runUserCode
                    userCodeTimeout
                    (fun () ->
                        let shown = described |> Array.filter (isMissing >> not)
                        finish (Array.append shown [| timedOutRow |]))
                    (fun () ->
                        bound
                        |> Array.iteri (fun i b ->
                            let value = b.Value
                            let typeName = formatType value.FSharpType FSharpDisplayContext.Empty value.ReflectionType
                            described[i] <- Values.describe registry b.Name value.ReflectionValue value.ReflectionType typeName)

                        finish described)
        }
