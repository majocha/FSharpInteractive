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

/// For each line, whether it starts inside a string or a comment that began on a line above. The
/// text of such a line can start at column 0, and it does not begin a block. When the text leaves a
/// string or a comment open, all are false: a missing quote would make strings of the code below it.
let private insideLiterals (lines: string[]) : bool[] =
    match Lexer.tokenizeWithState (String.Join("\n", lines)) with
    | struct (tokens, Lexer.Unclosed.Nothing) ->
        let starts = lines |> Array.scan (fun start line -> start + line.Length + 1) 0
        let inside = Array.create lines.Length false

        for t in tokens do
            if t.Kind = Lexer.TokenKind.String || t.Kind = Lexer.TokenKind.Comment then
                let found = Array.BinarySearch(starts, t.Start)
                let mutable line = if found >= 0 then found + 1 else ~~~found

                while line < lines.Length && starts[line] < t.End do
                    inside[line] <- true
                    line <- line + 1

        inside
    | _ -> Array.create lines.Length false

/// The first and last line (0-based, inclusive) of the top-level block that contains `caretLine`,
/// or None when the caret is on an empty line outside any block.
let find (lines: string[]) (caretLine: int) : (int * int) option =
    let inside = if caretLine < 0 || caretLine >= lines.Length then [||] else insideLiterals lines

    if inside.Length = 0 || (isBlank lines[caretLine] && not inside[caretLine]) then
        None
    else
        let isStart i = not inside[i] && isStart lines[i]

        // Up to the line that starts the block.
        let rec up i =
            if i > 0 && not (isStart i) then up (i - 1) else i

        // A declaration's attributes and comments start the block above it.
        let rec prefixes i =
            if i > 0 && not (isBlank lines[i - 1]) && isStart (i - 1) && isPrefix lines[i - 1] then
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
                elif isStart i && hasBody then last
                else down (i + 1) i (hasBody || not (isPrefix line) || not (isStart i))

        let first = prefixes (up caretLine)
        Some(first, down (first + 1) first (not (isPrefix lines[first])))

/// The next line after `line` that is not empty, or `line` + 1 at the end of the text.
let nextCodeLine (lines: string[]) (line: int) =
    let rec skip i =
        if i < lines.Length && isBlank lines[i] then skip (i + 1) else i

    min (skip (line + 1)) (max 0 (lines.Length - 1))
