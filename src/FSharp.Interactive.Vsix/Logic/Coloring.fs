/// The colors of code in the transcript and in the input box. The lexer knows keywords, strings,
/// comments and numbers. The compiler in the host also knows what each name is (a function, a type,
/// a module) and sends it with the result of the cell (`ExecuteResult.colors`) and with the check
/// of the input (`CheckResult.colors`). A name's compiler color replaces the
/// lexer's color, also in a string (the `%d` of a printf format).
module FSharp.Interactive.Logic.Coloring

open System
open FSharp.Interactive.Protocol

/// A part of the code with one color: the compiler's kind (a SemanticClassificationType name),
/// or null for the lexer's color, `Token`. Text between tokens has the token kind Identifier.
[<Struct>]
type Part =
    {
        Start: int
        Length: int
        Token: Lexer.TokenKind
        Kind: string
    }

// The Visual Studio classifications of each compiler kind, as the F# editor uses them, best first.
// The F# editor has its own classifications (FSharp.*) for some kinds; another name follows them
// in case the F# editor is not installed.
let private table =
    dict
        [
            "ReferenceType", [ "class name" ]
            "Type", [ "class name" ]
            "TypeDef", [ "class name" ]
            "Module", [ "class name" ]
            "Exception", [ "class name" ]
            "ConstructorForReferenceType", [ "class name" ]
            "ValueType", [ "struct name"; "class name" ]
            "ConstructorForValueType", [ "struct name"; "class name" ]
            "Interface", [ "interface name"; "class name" ]
            "Delegate", [ "delegate name"; "class name" ]
            "UnionCase", [ "enum name"; "class name" ]
            "Enumeration", [ "enum name"; "class name" ]
            "TypeArgument", [ "type parameter name" ]
            "Namespace", [ "namespace name" ]
            "Function", [ "FSharp.Function"; "method name" ]
            "Method", [ "method name" ]
            "ExtensionMethod", [ "extension method name"; "method name" ]
            "Property", [ "property name" ]
            "RecordField", [ "property name" ]
            "RecordFieldAsFunction", [ "property name" ]
            "Field", [ "field name" ]
            "UnionCaseField", [ "field name" ]
            "Event", [ "event name" ]
            "Literal", [ "constant name" ]
            "LocalValue", [ "local name" ]
            "NamedArgument", [ "label name" ]
            "MutableVar", [ "FSharp.MutableVar" ]
            "MutableRecordField", [ "FSharp.MutableVar" ]
            "DisposableType", [ "FSharp.DisposableType"; "class name" ]
            "DisposableTopLevelValue", [ "FSharp.DisposableTopLevelValue" ]
            "DisposableLocalValue", [ "FSharp.DisposableLocalValue" ]
            "Printf", [ "FSharp.Printf" ]
            "ComputationExpression", [ "keyword" ]
            "IntrinsicFunction", [ "keyword" ]
            "Operator", [ "operator" ]
        ]

/// The compiler kinds that have a color.
let kinds = Seq.toArray table.Keys

/// The Visual Studio classifications of a compiler kind, best first; empty for a kind without a color.
let classifications (kind: string) =
    match table.TryGetValue kind with
    | true, names -> names
    | _ -> []

/// The spans as (start, end, kind) in the code, in order and without overlaps. A span that is not
/// in the code (the code shows only its first lines) is not used.
let offsets (code: string) (spans: ColorSpan[]) : struct (int * int * string)[] =
    let lineStarts = [| yield 0; for i in 0 .. code.Length - 1 do if code[i] = '\n' then yield i + 1 |]

    let lineEnd line =
        if line + 1 < lineStarts.Length then lineStarts[line + 1] - 1 else code.Length

    // The start of the rest of a span after `start`, without the dots of a long name.
    let rec rest start finish =
        if start < finish && code[start] = '.' then rest (start + 1) finish else start

    spans
    |> Array.choose (fun s ->
        let line = s.line - 1

        if line < 0 || line >= lineStarts.Length || isNull s.kind || s.startColumn < 0 then
            None
        else
            let finish = lineEnd line
            let a = min (lineStarts[line] + s.startColumn) finish
            let b = min (lineStarts[line] + s.endColumn) finish
            if b > a then Some(struct (a, b, s.kind)) else None)
    // A stable sort: of two spans at the same place, the first one stays. Of two spans with the
    // same start, the shorter one comes first.
    |> List.ofArray
    |> List.sortBy (fun struct (a, b, _) -> a, b)
    |> List.fold
        (fun (kept: struct (int * int * string) list) (struct (a, b, kind) as span) ->
            match kept with
            // The compiler can give a function the span of its full name, "List.map", over the
            // span of the module, "List". The rest after the dot keeps the function's color.
            | struct (_, lastEnd, _) :: _ when a < lastEnd && lastEnd < b && code[lastEnd] = '.' ->
                let start = rest lastEnd b
                if start < b then struct (start, b, kind) :: kept else kept
            | struct (_, lastEnd, _) :: _ when a < lastEnd -> kept
            | _ -> span :: kept)
        []
    |> List.rev
    |> List.toArray

/// The parts of text of this length with their colors: the lexer's tokens, with the names of the
/// compiler over them. `names` are (start, end, kind), in order and without overlaps (`offsets`).
let partsOf (length: int) (tokens: Lexer.Token[]) (names: struct (int * int * string)[]) : Part[] =
    let result = ResizeArray<Part>(tokens.Length * 2 + 1)

    let add start finish token kind =
        result.Add { Start = start; Length = finish - start; Token = token; Kind = kind }

    // pos: the start of the next part; i: the first token that can contain it; j: the next name.
    // A loop, not recursion: long code has many parts, and a Debug build does not make tail calls.
    let mutable pos = 0
    let mutable i = 0
    let mutable j = 0

    while pos < length do
        let nameStart = if j < names.Length then (let struct (a, _, _) = names[j] in a) else length

        if pos >= nameStart then
            let struct (_, finish, kind) = names[j]
            let finish = min finish length

            if finish > pos then
                add pos finish Lexer.TokenKind.Identifier kind
                pos <- finish

            j <- j + 1
        elif i < tokens.Length && tokens[i].End <= pos then
            i <- i + 1
        elif i < tokens.Length && tokens[i].Start <= pos then
            let finish = min tokens[i].End nameStart
            add pos finish tokens[i].Kind null
            pos <- finish
        else
            let finish = if i < tokens.Length then min tokens[i].Start nameStart else nameStart
            add pos finish Lexer.TokenKind.Identifier null
            pos <- finish

    result.ToArray()

/// The parts of the code with their colors: the lexer's tokens, with the spans of the compiler
/// over them. `spans` can be null.
let parts (code: string) (tokens: Lexer.Token[]) (spans: ColorSpan[]) : Part[] =
    let names = if isNull spans || spans.Length = 0 then [||] else offsets code spans
    partsOf code.Length tokens names
