/// The top-level block around the caret: what "send to F# Interactive" sends without a selection.
module FSharp.Interactive.Logic.Blocks

open System

let private isBlank (line: string) = String.IsNullOrWhiteSpace line

let private startsAtColumnZero (line: string) =
    line.Length > 0 && not (Char.IsWhiteSpace line[0])

let private startsWithWord (line: string) (word: string) =
    line.StartsWith(word, StringComparison.Ordinal)
    && (line.Length = word.Length || not (Lexer.isIdentifierChar line[word.Length]))

/// Lines at column 0 that carry on the declaration above them.
let private continuationWords = [ "and"; "with"; "elif"; "else"; "then"; "finally"; "end"; "in"; "done" ]

let private isContinuation (line: string) =
    match line[0] with
    | ')' | ']' | '}' -> true
    | '(' when line.StartsWith "(*" -> false
    // $"..", @"..", $@"..", @$"..": a string, not an operator.
    | '$' | '@' when line.TrimStart('$', '@').StartsWith "\"" -> false
    | c when Lexer.isOperatorChar c && not (line.StartsWith "//") -> true
    | _ -> continuationWords |> List.exists (startsWithWord line)

/// Attribute and comment lines belong to the declaration below them.
let private isPrefix (line: string) =
    line.StartsWith "[<" || line.StartsWith "//" || line.StartsWith "(*"

/// A line that begins a top-level declaration, expression or directive.
let private isStart (line: string) =
    startsAtColumnZero line && not (isContinuation line)

/// The first and last line (0-based, inclusive) of the top-level block that contains `caretLine`,
/// or None when the caret is on an empty line outside any block.
let find (lines: string[]) (caretLine: int) : (int * int) option =
    if caretLine < 0 || caretLine >= lines.Length || isBlank lines[caretLine] then
        None
    else
        // Up to the line that starts the block.
        let mutable first = caretLine

        while first > 0 && not (isStart lines[first]) do
            first <- first - 1

        // A declaration's attributes and comments start the block above it.
        while first > 0 && not (isBlank lines[first - 1]) && isStart lines[first - 1] && isPrefix lines[first - 1] do
            first <- first - 1

        // Down to the line before the next block starts.
        let mutable hasBody = not (isPrefix lines[first])
        let mutable last = first
        let mutable i = first + 1
        let mutable stop = false

        while not stop && i < lines.Length do
            let line = lines[i]

            if isBlank line then
                i <- i + 1
            elif isStart line && hasBody then
                stop <- true
            else
                if not (isPrefix line) || not (isStart line) then hasBody <- true
                last <- i
                i <- i + 1

        Some(first, last)

/// The next line after `line` that is not empty, or `line` + 1 at the end of the text.
let nextCodeLine (lines: string[]) (line: int) =
    let mutable i = line + 1

    while i < lines.Length && isBlank lines[i] do
        i <- i + 1

    min i (max 0 (lines.Length - 1))
