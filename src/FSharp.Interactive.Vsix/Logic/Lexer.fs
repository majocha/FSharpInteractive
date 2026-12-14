/// A small F# tokenizer for colors and for the "is this input complete" test. It does not need to
/// be exact: the compiler in the host process has the last word. It must never throw.
///
/// It runs for each change of the input and for each cell of the transcript, so it allocates only
/// its result. Each step matches the character at the position and the next one against the token
/// rules, in order (`step`).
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

// The keywords by their first letter (all are lowercase), for a lookup without a substring.
let private keywordsByLetter =
    Array.init 26 (fun k -> keywords |> Seq.filter (fun w -> int w[0] - int 'a' = k) |> Array.ofSeq)

/// The `length` characters of `text` from `start` are a keyword.
let private isKeyword (text: string) (start: int) (length: int) =
    match text[start] with
    | c when c >= 'a' && c <= 'z' ->
        let candidates = keywordsByLetter[int c - int 'a']
        let mutable found = false
        let mutable k = 0

        while not found && k < candidates.Length do
            let w = candidates[k]
            found <- w.Length = length && String.CompareOrdinal(text, start, w, 0, length) = 0
            k <- k + 1

        found
    | _ -> false

/// The character at `i`, or '\000' after the end.
let inline private at (text: string) (i: int) = if i < text.Length then text[i] else '\000'

/// The position after the characters from `j` that `accept` accepts.
let inline private skipWhile ([<InlineIfLambda>] accept: char -> bool) (text: string) (j: int) =
    let mutable j = j

    while j < text.Length && accept text[j] do
        j <- j + 1

    j

let private (|Space|_|) (c: char) = Char.IsWhiteSpace c
let private (|Digit|_|) (c: char) = Char.IsDigit c
let private (|Letter|_|) (c: char) = Char.IsLetter c
let private (|IdentifierStart|_|) (c: char) = isIdentifierStart c
let private (|OperatorChar|_|) (c: char) = isOperatorChar c
let private (|PunctuationChar|_|) (c: char) = punctuationChars.IndexOf c >= 0

/// A string literal starts at `i` with the character `c`: "..", @"..", $"..", $@"..", @$"..", each
/// also with three quotes. Gives the position of the (first) quote, and whether it is verbatim.
[<return: Struct>]
let private (|StringStart|_|) (text: string) (i: int) (c: char) =
    match c, at text (i + 1), at text (i + 2) with
    | '"', _, _ -> ValueSome(struct (i, false))
    | ('@' | '$'), '"', _ -> ValueSome(struct (i + 1, c = '@'))
    | ('@' | '$'), (('@' | '$') as d), '"' -> ValueSome(struct (i + 2, c = '@' || d = '@'))
    | _ -> ValueNone

/// The end (exclusive) of a string literal whose body starts at `start`, and whether it closed.
let private scanString (text: string) (start: int) (verbatim: bool) (triple: bool) =
    let mutable j = start
    let mutable closed = false

    while not closed && j < text.Length do
        match text[j], at text (j + 1), at text (j + 2) with
        | '"', '"', '"' when triple ->
            j <- j + 3
            closed <- true
        | _ when triple -> j <- j + 1
        | '"', '"', _ when verbatim -> j <- j + 2
        | '"', _, _ ->
            j <- j + 1
            closed <- true
        | '\\', _, _ when not verbatim -> j <- j + 2
        | _ -> j <- j + 1

    // Suffixes: "abc"B
    if closed && at text j = 'B' then
        j <- j + 1

    struct (min j text.Length, closed)

/// The end (exclusive) of a nested (* *) comment that starts at `i`, and whether it closed.
let private scanComment (text: string) (i: int) =
    let mutable depth = 1
    let mutable j = i + 2

    while depth > 0 && j < text.Length do
        match text[j], at text (j + 1), at text (j + 2) with
        | '(', '*', c when c <> ')' ->
            depth <- depth + 1
            j <- j + 2
        | '*', ')', _ ->
            depth <- depth - 1
            j <- j + 2
        | '"', _, _ ->
            // Strings inside comments are skipped, so "*)" in them does not end the comment.
            let struct (e, _) = scanString text (j + 1) false false
            j <- e
        | _ -> j <- j + 1

    struct (min j text.Length, depth = 0)

let private isLineStart (text: string) (i: int) =
    let mutable j = i - 1

    while j >= 0 && (text[j] = ' ' || text[j] = '\t') do
        j <- j - 1

    j < 0 || text[j] = '\n' || text[j] = '\r'

let private lineEnd (text: string) (i: int) =
    match text.IndexOf('\n', i) with
    | -1 -> text.Length
    | e -> e

/// One step of the tokenizer: whitespace to skip, or a token. Each gives where it ends.
[<Struct>]
type private Step =
    | Skip of skipEnd: int
    | Emit of kind: TokenKind * tokenEnd: int * unclosed: Unclosed

let private token kind e = Emit(kind, e, Unclosed.Nothing)

let private stringToken (text: string) (quote: int) (verbatim: bool) =
    let triple = at text (quote + 1) = '"' && at text (quote + 2) = '"'
    let struct (e, closed) = scanString text (if triple then quote + 3 else quote + 1) verbatim triple
    Emit(TokenKind.String, e, (if closed then Unclosed.Nothing else Unclosed.String))

/// A char literal ('a', '\n', '\'', 'A'B) or a type variable ('T, 'a). A lone ' is an operator.
let private quoteToken (text: string) (i: int) =
    let charEnd =
        match at text (i + 1), at text (i + 2) with
        | '\\', _ ->
            // An escape: the closing quote is at most 10 characters after the opening one.
            let close = if i + 3 <= text.Length then text.IndexOf('\'', i + 3, min 8 (text.Length - i - 3)) else -1
            if close > 0 then close + 1 else -1
        | _, '\'' -> i + 3
        | _ -> -1

    if charEnd > 0 then
        token TokenKind.String (if at text charEnd = 'B' then charEnd + 1 else charEnd)
    else
        let j = skipWhile isIdentifierChar text (i + 1)
        token (if j > i + 1 then TokenKind.TypeVariable else TokenKind.Operator) j

/// ``an identifier``: it ends at the closing backticks, or at the end of the line.
let private backtickEnd (text: string) (i: int) =
    let e = lineEnd text i
    let close = text.IndexOf("``", i + 2, e - i - 2, StringComparison.Ordinal)
    if close < 0 then e else close + 2

let private numberEnd (text: string) (i: int) =
    let hex = (match at text (i + 1) with 'x' | 'X' -> true | _ -> false)
    let mutable j = i + 1
    let mutable more = true

    while more && j < text.Length do
        more <-
            match text[j] with
            | c when isIdentifierChar c -> true
            | '.' -> Char.IsDigit(at text (j + 1))
            // An exponent: 1e-3, 2.5E+10
            | '+' | '-' -> not hex && (match text[j - 1] with 'e' | 'E' -> true | _ -> false)
            | _ -> false

        if more then
            j <- j + 1

    j

/// An identifier or a keyword, with let! use! do! yield! return! match! and!.
let private wordToken (text: string) (i: int) =
    let j = skipWhile isIdentifierChar text (i + 1)
    let e = if at text j = '!' && isKeyword text i (j - i + 1) then j + 1 else j
    token (if isKeyword text i (e - i) then TokenKind.Keyword else TokenKind.Identifier) e

/// An operator ends before a // comment.
let private operatorEnd (text: string) (i: int) =
    let mutable j = i + 1

    while j < text.Length && isOperatorChar text[j] && not (text[j] = '/' && at text (j + 1) = '/') do
        j <- j + 1

    j

/// The token rules, in order: the first rule that matches the text at `i` makes the step.
let private step (text: string) (i: int) =
    match text[i], at text (i + 1) with
    | Space, _ -> Skip(skipWhile (fun c -> Char.IsWhiteSpace c) text (i + 1))
    | '/', '/' -> token TokenKind.Comment (lineEnd text i)
    | '(', '*' when at text (i + 2) <> ')' ->
        let struct (e, closed) = scanComment text i
        Emit(TokenKind.Comment, e, (if closed then Unclosed.Nothing else Unclosed.Comment))
    | StringStart text i (struct (quote, verbatim)), _ -> stringToken text quote verbatim
    | '\'', _ -> quoteToken text i
    | '`', '`' -> token TokenKind.Identifier (backtickEnd text i)
    | '#', Letter when isLineStart text i -> token TokenKind.Preprocessor (skipWhile isIdentifierChar text (i + 1))
    | Digit, _ -> token TokenKind.Number (numberEnd text i)
    | IdentifierStart, _ -> wordToken text i
    | OperatorChar, _ -> token TokenKind.Operator (operatorEnd text i)
    | PunctuationChar, _ -> token TokenKind.Punctuation (i + 1)
    | _ -> token TokenKind.Operator (i + 1)

/// The token buffer of each thread. It stays for the next call, so a call allocates only its
/// result. A buffer for a very large text does not stay.
[<AbstractClass; Sealed>]
type private TokenBuffer =
    [<ThreadStatic; DefaultValue>]
    static val mutable private tokens: Token[]

    static member Take() =
        match TokenBuffer.tokens with
        | null -> Array.zeroCreate 64
        | b ->
            TokenBuffer.tokens <- null
            b

    static member Return(b: Token[]) =
        if b.Length <= 16384 then
            TokenBuffer.tokens <- b

/// The tokens of `text` (whitespace is not a token) and what is left open at its end.
let tokenizeWithState (text: string) : struct (Token[] * Unclosed) =
    if String.IsNullOrEmpty text then
        struct (Array.Empty(), Unclosed.Nothing)
    else
        let mutable buffer = TokenBuffer.Take()
        let mutable count = 0
        let mutable unclosed = Unclosed.Nothing
        let mutable i = 0

        while i < text.Length do
            match step text i with
            | Skip e -> i <- e
            | Emit(kind, e, left) ->
                if e > i then
                    if count = buffer.Length then
                        Array.Resize(&buffer, buffer.Length * 2)

                    buffer[count] <- { Kind = kind; Start = i; Length = e - i }
                    count <- count + 1

                if left <> Unclosed.Nothing then
                    unclosed <- left

                // Each step moves on, so the loop ends whatever the text.
                i <- max e (i + 1)

        let result = Array.sub buffer 0 count
        TokenBuffer.Return buffer
        struct (result, unclosed)

let tokenize (text: string) =
    let struct (tokens, _) = tokenizeWithState text
    tokens
