/// A small F# tokenizer for colors and for the "is this input complete" test. It does not need to
/// be exact: the compiler in the host process has the last word. It must never throw.
module FSharp.Interactive.Logic.Lexer

open System
open System.Collections.Generic

type TokenKind =
    | Keyword = 0
    | Identifier = 1
    | String = 2
    | Comment = 3
    | Number = 4
    | Operator = 5
    | Punctuation = 6
    | Preprocessor = 7
    | TypeVariable = 8

[<Struct>]
type Token =
    {
        Kind: TokenKind
        Start: int
        Length: int
    }

    member t.End = t.Start + t.Length

/// What the text leaves open at its end.
type Unclosed =
    | Nothing = 0
    | String = 1
    | Comment = 2

let keywords =
    HashSet<string>(
        [
            "abstract"; "and"; "as"; "assert"; "base"; "begin"; "class"; "default"; "delegate"; "do"; "done"
            "downcast"; "downto"; "elif"; "else"; "end"; "exception"; "extern"; "false"; "finally"; "fixed"
            "for"; "fun"; "function"; "global"; "if"; "in"; "inherit"; "inline"; "interface"; "internal"
            "lazy"; "let"; "match"; "member"; "module"; "mutable"; "namespace"; "new"; "not"; "null"; "of"
            "open"; "or"; "override"; "private"; "public"; "rec"; "return"; "select"; "sig"; "static"
            "struct"; "then"; "to"; "true"; "try"; "type"; "upcast"; "use"; "val"; "void"; "when"; "while"
            "with"; "yield"; "const"; "and!"; "let!"; "use!"; "do!"; "yield!"; "return!"; "match!"
        ],
        StringComparer.Ordinal
    )

let private operatorChars = "!%&*+-./<=>?@^|~:$"
let private punctuationChars = "()[]{},;`"

let isOperatorChar (c: char) = operatorChars.IndexOf c >= 0
let isIdentifierStart (c: char) = Char.IsLetter c || c = '_'
let isIdentifierChar (c: char) = Char.IsLetterOrDigit c || c = '_' || c = '\''

/// The end (exclusive) of a string literal whose opening quote(s) end at `i`, and whether it closed.
let private scanString (text: string) (i: int) (verbatim: bool) (triple: bool) =
    let n = text.Length
    let mutable j = i
    let mutable closed = false

    while not closed && j < n do
        let c = text[j]

        if triple then
            if c = '"' && j + 2 < n && text[j + 1] = '"' && text[j + 2] = '"' then
                j <- j + 3
                closed <- true
            else
                j <- j + 1
        elif verbatim then
            if c = '"' then
                if j + 1 < n && text[j + 1] = '"' then j <- j + 2
                else
                    j <- j + 1
                    closed <- true
            else
                j <- j + 1
        elif c = '\\' then
            j <- j + 2
        elif c = '"' then
            j <- j + 1
            closed <- true
        else
            j <- j + 1

    // Suffixes: "abc"B
    if closed && j < n && text[j] = 'B' then j <- j + 1
    min j n, closed

/// The end (exclusive) of a nested (* *) comment starting at `i`, and whether it closed.
let private scanComment (text: string) (i: int) =
    let n = text.Length
    let mutable depth = 1
    let mutable j = i + 2

    while depth > 0 && j < n do
        if text[j] = '(' && j + 1 < n && text[j + 1] = '*' && not (j + 2 < n && text[j + 2] = ')') then
            depth <- depth + 1
            j <- j + 2
        elif text[j] = '*' && j + 1 < n && text[j + 1] = ')' then
            depth <- depth - 1
            j <- j + 2
        elif text[j] = '"' then
            // Strings inside comments are skipped, so "*)" in them does not end the comment.
            let e, _ = scanString text (j + 1) false false
            j <- e
        else
            j <- j + 1

    min j n, depth = 0

let private isLineStart (text: string) (i: int) =
    let mutable j = i - 1

    while j >= 0 && (text[j] = ' ' || text[j] = '\t') do
        j <- j - 1

    j < 0 || text[j] = '\n' || text[j] = '\r'

/// The tokens of `text` (whitespace is not a token) and what is left open at its end.
let tokenizeWithState (text: string) : Token[] * Unclosed =
    let tokens = ResizeArray<Token>()
    let n = if isNull text then 0 else text.Length
    let mutable i = 0
    let mutable unclosed = Unclosed.Nothing

    let add kind start finish =
        if finish > start then
            tokens.Add { Kind = kind; Start = start; Length = finish - start }

    while i < n do
        let c = text[i]
        let next = if i + 1 < n then text[i + 1] else '\000'

        if Char.IsWhiteSpace c then
            i <- i + 1
        elif c = '/' && next = '/' then
            let e = text.IndexOf('\n', i)
            let e = if e < 0 then n else e
            add TokenKind.Comment i e
            i <- e
        elif c = '(' && next = '*' && not (i + 2 < n && text[i + 2] = ')') then
            let e, closed = scanComment text i
            add TokenKind.Comment i e
            if not closed then unclosed <- Unclosed.Comment
            i <- e
        elif c = '"' || ((c = '@' || c = '$') && (next = '"' || ((next = '@' || next = '$') && i + 2 < n && text[i + 2] = '"'))) then
            // "..", @"..", $"..", $@"..", @$"..", """..""", $"""..."""
            let mutable j = i
            let mutable verbatim = false

            while text[j] <> '"' do
                if text[j] = '@' then verbatim <- true
                j <- j + 1

            let triple = j + 2 < n && text[j + 1] = '"' && text[j + 2] = '"'
            let bodyStart = if triple then j + 3 else j + 1
            let e, closed = scanString text bodyStart verbatim triple
            add TokenKind.String i e
            if not closed then unclosed <- Unclosed.String
            i <- e
        elif c = '\'' then
            // A char literal ('a', '\n', '\'', 'A') or a type variable ('T, 'a).
            let charEnd =
                if next = '\\' then
                    let close = if i + 3 <= n then text.IndexOf('\'', i + 3) else -1
                    if close > 0 && close - i <= 10 then close + 1 else -1
                elif i + 2 < n && text[i + 2] = '\'' then
                    i + 3
                else
                    -1

            if charEnd > 0 then
                let e = if charEnd < n && text[charEnd] = 'B' then charEnd + 1 else charEnd
                add TokenKind.String i e
                i <- e
            else
                let mutable j = i + 1

                while j < n && isIdentifierChar text[j] do
                    j <- j + 1

                add (if j > i + 1 then TokenKind.TypeVariable else TokenKind.Operator) i (max j (i + 1))
                i <- max j (i + 1)
        elif c = '`' && next = '`' then
            let close = text.IndexOf("``", i + 2, StringComparison.Ordinal)
            let lineEnd = text.IndexOf('\n', i)
            let e = if close < 0 || (lineEnd >= 0 && close > lineEnd) then (if lineEnd < 0 then n else lineEnd) else close + 2
            add TokenKind.Identifier i e
            i <- e
        elif c = '#' && isLineStart text i && i + 1 < n && Char.IsLetter next then
            let mutable j = i + 1

            while j < n && isIdentifierChar text[j] do
                j <- j + 1

            add TokenKind.Preprocessor i j
            i <- j
        elif Char.IsDigit c then
            let mutable j = i + 1

            while j < n
                  && (isIdentifierChar text[j]
                      || (text[j] = '.' && j + 1 < n && Char.IsDigit text[j + 1])
                      || ((text[j] = '+' || text[j] = '-') && (text[j - 1] = 'e' || text[j - 1] = 'E') && not (text.Length > i + 1 && (text[i + 1] = 'x' || text[i + 1] = 'X')))) do
                j <- j + 1

            add TokenKind.Number i j
            i <- j
        elif isIdentifierStart c then
            let mutable j = i + 1

            while j < n && isIdentifierChar text[j] do
                j <- j + 1

            // let! use! do! yield! return! match! and!
            let e = if j < n && text[j] = '!' && keywords.Contains(text.Substring(i, j - i) + "!") then j + 1 else j
            let word = text.Substring(i, e - i)
            add (if keywords.Contains word then TokenKind.Keyword else TokenKind.Identifier) i e
            i <- e
        elif isOperatorChar c then
            let mutable j = i + 1

            while j < n && isOperatorChar text[j] && not (text[j] = '/' && j + 1 < n && text[j + 1] = '/') do
                j <- j + 1

            add TokenKind.Operator i j
            i <- j
        elif punctuationChars.IndexOf c >= 0 then
            add TokenKind.Punctuation i (i + 1)
            i <- i + 1
        else
            add TokenKind.Operator i (i + 1)
            i <- i + 1

    tokens.ToArray(), unclosed

let tokenize (text: string) = fst (tokenizeWithState text)
