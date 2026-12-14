/// When Enter runs the input and when it starts a new line, and how deep the new line is indented.
module FSharp.Interactive.Logic.Submission

open System
open FSharp.Interactive.Logic.Lexer

/// Keywords after which an expression or a declaration must continue.
let private continuing =
    set [
        "in"; "then"; "else"; "elif"; "do"; "with"; "of"; "when"; "try"; "finally"; "function"; "fun"
        "match"; "match!"; "if"; "begin"; "struct"; "sig"; "class"; "interface"; "inherit"; "and"; "or"
        "lazy"; "assert"; "yield"; "yield!"; "return"; "return!"; "use"; "use!"; "let"; "let!"; "do!"; "rec"
        "mutable"; "type"; "new"; "to"; "downto"; "while"; "for"; "module"; "namespace"; "open"
        "member"; "override"; "default"; "abstract"; "static"; "val"; "inline"; "private"; "internal"
        "public"; "exception"; "upcast"; "downcast"; "not"; "and!"
    ]

/// Operators after which the expression must continue. Brackets are punctuation, not operators.
/// Only `>` and `>>` may end an expression: they close type arguments (typeof<int>).
let private continuingOperator (op: string) = op |> Seq.exists (fun c -> c <> '>')

let private lines (text: string) = text.Replace("\r\n", "\n").Split('\n')

let private indentOf (line: string) = line.Length - line.TrimStart(' ', '\t').Length

/// Brackets left open, innermost last.
let private openBrackets (text: string) (tokens: Token[]) =
    let stack = Collections.Generic.Stack<string>()

    for t in tokens do
        match t.Kind with
        | TokenKind.Punctuation ->
            match text[t.Start] with
            | '(' | '[' | '{' -> stack.Push(string text[t.Start])
            | ')' | ']' | '}' -> if stack.Count > 0 then stack.Pop() |> ignore
            | _ -> ()
        | TokenKind.Keyword ->
            match text.Substring(t.Start, t.Length) with
            | "begin" -> stack.Push "begin"
            | "end" -> if stack.Count > 0 then stack.Pop() |> ignore
            | _ -> ()
        | _ -> ()

    stack.Count

/// Ends with `;;`: an explicit "run this", as in dotnet fsi.
let endsWithDoubleSemicolon (text: string) = text.TrimEnd().EndsWith(";;", StringComparison.Ordinal)

/// The code without a final `;;`.
let stripDoubleSemicolon (text: string) =
    let t = text.TrimEnd()
    if t.EndsWith(";;", StringComparison.Ordinal) then t.Substring(0, t.Length - 2).TrimEnd() else t

/// When Enter adds a line (the default), Enter after a final `;;` runs the input, as in the F#
/// Interactive console: the code before the caret ends with `;;`, and only white space follows.
let endsWithRun (beforeCaret: string) (afterCaret: string) =
    String.IsNullOrWhiteSpace afterCaret && beforeCaret.TrimEnd().EndsWith(";;", StringComparison.Ordinal)

/// True when Enter should run `text` rather than start a new line. Like IPython: a block that
/// continues on indented lines ends with an empty line.
let isComplete (text: string) =
    if String.IsNullOrWhiteSpace text then
        false
    elif endsWithDoubleSemicolon text then
        true
    else
        let all = lines text
        let last = all[all.Length - 1]
        let multiLine = all |> Array.filter (String.IsNullOrWhiteSpace >> not) |> Array.length > 1

        if multiLine && String.IsNullOrWhiteSpace last then
            // An empty last line ends the block, unless a string or comment is still open.
            let struct (_, unclosed) = tokenizeWithState text
            unclosed = Unclosed.Nothing
        else
            let struct (tokens, unclosed) = tokenizeWithState text

            if unclosed <> Unclosed.Nothing then
                false
            elif openBrackets text tokens > 0 then
                false
            elif multiLine && indentOf last > 0 then
                false
            else
                let significant = tokens |> Array.filter (fun t -> t.Kind <> TokenKind.Comment)

                if significant.Length = 0 then
                    // Only comments: nothing to run.
                    false
                else
                    let lastToken = significant[significant.Length - 1]
                    let lastText = text.Substring(lastToken.Start, lastToken.Length)

                    match lastToken.Kind with
                    | TokenKind.Keyword -> not (continuing.Contains lastText)
                    | TokenKind.Operator -> not (continuingOperator lastText)
                    | TokenKind.Punctuation -> lastText <> "," && lastText <> ";"
                    | _ -> true

/// The indentation for a new line after `lineText`, the line the caret is on.
let indentAfter (lineText: string) =
    let indent = indentOf lineText
    let trimmed = lineText.TrimEnd()
    let tokens = tokenize trimmed |> Array.filter (fun t -> t.Kind <> TokenKind.Comment)

    if tokens.Length = 0 then
        indent
    else
        let lastToken = tokens[tokens.Length - 1]
        let lastText = trimmed.Substring(lastToken.Start, lastToken.Length)

        let opens =
            match lastToken.Kind with
            | TokenKind.Keyword ->
                List.contains lastText [ "then"; "else"; "do"; "with"; "try"; "finally"; "function"; "begin"; "struct"; "class"; "interface"; "sig"; "lazy" ]
            | TokenKind.Operator ->
                // The lexer makes `[|`, `{|` and `[<` a bracket and an operator: look at both.
                let withBracket = if lastToken.Start > 0 then trimmed.Substring(lastToken.Start - 1, lastToken.Length + 1) else lastText
                lastText = "=" || lastText.EndsWith "->" || lastText = "<-" || lastText = "|>"
                || withBracket = "[|" || withBracket = "{|" || withBracket = "[<"
            | TokenKind.Punctuation -> lastText = "(" || lastText = "[" || lastText = "{"
            | _ -> false

        if opens then indent + 4 else indent

/// Directives that the window does itself: FSI's own versions need a console (#clear) or end
/// the process as if it failed (#quit).
/// Code that starts with a pipe, such as one step of a pipeline (`|> List.map f`), continues the last
/// result: `it |> List.map f`. Other code does not change.
let pipelineStep (code: string) =
    let trimmed = code.TrimStart()

    if trimmed.StartsWith("|>", StringComparison.Ordinal)
       || trimmed.StartsWith("||>", StringComparison.Ordinal)
       || trimmed.StartsWith("|||>", StringComparison.Ordinal) then
        "it " + trimmed
    else
        code

type LocalDirective =
    | Clear
    | Quit

/// The directive when the whole submission is `#clear`, `#quit` or `#exit` (with or without `;;`).
let localDirective (text: string) =
    match (stripDoubleSemicolon text).Trim() with
    | "#clear" -> Some Clear
    | "#quit"
    | "#exit" -> Some Quit
    | _ -> None
