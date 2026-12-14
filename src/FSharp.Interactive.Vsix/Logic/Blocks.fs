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
        let rec up i =
            if i > 0 && not (isStart lines[i]) then up (i - 1) else i

        // A declaration's attributes and comments start the block above it.
        let rec prefixes i =
            if i > 0 && not (isBlank lines[i - 1]) && isStart lines[i - 1] && isPrefix lines[i - 1] then
                prefixes (i - 1)
            else
                i

        // Down to the line before the next block starts. A block that has only attributes and
        // comments so far takes the next declaration as its body.
        let rec down i last hasBody =
            if i >= lines.Length then
                last
            else
                let line = lines[i]

                if isBlank line then down (i + 1) last hasBody
                elif isStart line && hasBody then last
                else down (i + 1) i (hasBody || not (isPrefix line) || not (isStart line))

        let first = prefixes (up caretLine)
        Some(first, down (first + 1) first (not (isPrefix lines[first])))

/// The next line after `line` that is not empty, or `line` + 1 at the end of the text.
let nextCodeLine (lines: string[]) (line: int) =
    let rec skip i =
        if i < lines.Length && isBlank lines[i] then skip (i + 1) else i

    min (skip (line + 1)) (max 0 (lines.Length - 1))
