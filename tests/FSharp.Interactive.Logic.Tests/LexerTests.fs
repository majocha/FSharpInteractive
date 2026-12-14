module FSharp.Interactive.Logic.Tests.LexerTests

open Xunit
open FSharp.Interactive.Logic.Lexer

let private tokens (text: string) =
    tokenize text |> Array.map (fun t -> t.Kind, text.Substring(t.Start, t.Length)) |> List.ofArray

let private single (text: string) =
    match tokens text with
    | [ t ] -> t
    | ts -> failwithf "Expected one token in %A, got %A" text ts

let private unclosedOf text =
    let struct (_, unclosed) = tokenizeWithState text
    unclosed

[<Fact>]
let ``keywords and identifiers`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Keyword, "let"; TokenKind.Identifier, "letx"; TokenKind.Operator, "="; TokenKind.Keyword, "match!" ],
        tokens "let letx = match!"
    )

[<Fact>]
let ``bang keywords are one token`` () =
    Assert.Equal((TokenKind.Keyword, "let!"), single "let!")
    Assert.Equal((TokenKind.Keyword, "yield!"), single "yield!")

[<Fact>]
let ``normal string with an escaped quote`` () =
    Assert.Equal((TokenKind.String, "\"a\\\"b\""), single "\"a\\\"b\"")

[<Fact>]
let ``verbatim string ends at the first single quote and keeps doubled quotes`` () =
    Assert.Equal((TokenKind.String, "@\"c:\\\""), single "@\"c:\\\"")
    Assert.Equal((TokenKind.String, "@\"a\"\"b\""), single "@\"a\"\"b\"")

[<Fact>]
let ``triple-quoted string contains single quotes`` () =
    let text = "\"\"\"a \"b\" c\"\"\""
    Assert.Equal((TokenKind.String, text), single text)

[<Fact>]
let ``interpolated strings are one string token`` () =
    Assert.Equal((TokenKind.String, "$\"x {y} z\""), single "$\"x {y} z\"")
    Assert.Equal((TokenKind.String, "$@\"c:\\{d}\""), single "$@\"c:\\{d}\"")
    Assert.Equal((TokenKind.String, "$\"\"\"a \"{b}\" c\"\"\""), single "$\"\"\"a \"{b}\" c\"\"\"")

[<Fact>]
let ``byte string suffix belongs to the string`` () =
    Assert.Equal((TokenKind.String, "\"abc\"B"), single "\"abc\"B")

[<Fact>]
let ``nested block comments are one token`` () =
    let text = "(* a (* b *) c *)"
    Assert.Equal((TokenKind.Comment, text), single text)

[<Fact>]
let ``a string in a comment does not end the comment`` () =
    let text = "(* \"*)\" *)"
    Assert.Equal((TokenKind.Comment, text), single text)

[<Fact>]
let ``(*) is the multiplication operator, not a comment`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Identifier, "List"; TokenKind.Operator, "."; TokenKind.Identifier, "reduce"
          TokenKind.Punctuation, "("; TokenKind.Operator, "*"; TokenKind.Punctuation, ")"; TokenKind.Identifier, "xs" ],
        tokens "List.reduce (*) xs"
    )

[<Fact>]
let ``line comment runs to the end of the line`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Identifier, "x"; TokenKind.Comment, "// note"; TokenKind.Identifier, "y" ],
        tokens "x // note\ny"
    )

[<Fact>]
let ``char literals are strings`` () =
    Assert.Equal((TokenKind.String, "'a'"), single "'a'")
    Assert.Equal((TokenKind.String, "'\\n'"), single "'\\n'")
    Assert.Equal((TokenKind.String, "'\\''"), single "'\\''")
    Assert.Equal((TokenKind.String, "'\"'"), single "'\"'")

[<Fact>]
let ``type variables are not char literals`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Punctuation, "("; TokenKind.Identifier, "x"; TokenKind.Operator, ":"; TokenKind.TypeVariable, "'a"
          TokenKind.Punctuation, ")" ],
        tokens "(x: 'a)"
    )
    Assert.Equal((TokenKind.TypeVariable, "'T"), single "'T")

[<Fact>]
let ``quoted identifier with spaces`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Keyword, "let"; TokenKind.Identifier, "``my value``"; TokenKind.Operator, "=" ],
        tokens "let ``my value`` ="
    )

[<Fact>]
let ``directives at line start are preprocessor tokens`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Preprocessor, "#r"; TokenKind.String, "\"nuget: Foo\"" ],
        tokens "#r \"nuget: Foo\""
    )
    Assert.Equal((TokenKind.Preprocessor, "#if"), List.head (tokens "x\n  #if DEBUG"  |> List.tail))

[<Fact>]
let ``hash not at line start is not a directive`` () =
    Assert.DoesNotContain(tokens "x #r", fun (k, _) -> k = TokenKind.Preprocessor)

[<Fact>]
let ``numbers`` () =
    Assert.Equal((TokenKind.Number, "1.5e-3"), single "1.5e-3")
    Assert.Equal((TokenKind.Number, "0x1Fuy"), single "0x1Fuy")
    Assert.Equal((TokenKind.Number, "42L"), single "42L")

[<Fact>]
let ``range is number, operator, number`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Number, "1"; TokenKind.Operator, ".."; TokenKind.Number, "10" ],
        tokens "1..10"
    )

[<Fact>]
let ``hex number does not take a minus sign after E`` () =
    Assert.Equal<(TokenKind * string) list>(
        [ TokenKind.Number, "0xE"; TokenKind.Operator, "-"; TokenKind.Number, "1" ],
        tokens "0xE-1"
    )

[<Fact>]
let ``unclosed state`` () =
    Assert.Equal(Unclosed.Nothing, unclosedOf "let s = \"abc\"")
    Assert.Equal(Unclosed.String, unclosedOf "let s = \"abc")
    Assert.Equal(Unclosed.String, unclosedOf "let s = \"\"\"abc\n\"def\"")
    Assert.Equal(Unclosed.Comment, unclosedOf "(* a (* b *)")
    Assert.Equal(Unclosed.Nothing, unclosedOf "List.reduce (*) xs")

[<Fact>]
let ``never throws on odd input`` () =
    for text in [ null; ""; "'"; "\""; "@"; "$"; "\"abc\\"; "'\\"; "``"; "#"; "(*"; "1e" ] do
        tokenizeWithState text |> ignore
