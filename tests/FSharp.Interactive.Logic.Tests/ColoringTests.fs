module FSharp.Interactive.Logic.Tests.ColoringTests

open Xunit
open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic
open FSharp.Interactive.Logic.Lexer

let private span line startColumn endColumn kind =
    { line = line; startColumn = startColumn; endColumn = endColumn; kind = kind }

/// Each part as its text and its color: the compiler kind, or the token kind.
let private parts (code: string) (spans: ColorSpan[]) =
    Coloring.parts code (tokenize code) spans
    |> Array.map (fun p -> code.Substring(p.Start, p.Length), (if isNull p.Kind then string p.Token else p.Kind))
    |> List.ofArray

[<Fact>]
let ``without spans the parts are the lexer's tokens and the text between them`` () =
    Assert.Equal<(string * string) list>(
        [ "let", "Keyword"; " ", "Identifier"; "x", "Identifier"; " ", "Identifier"; "=", "Operator"; " ", "Identifier"; "1", "Number" ],
        parts "let x = 1" null
    )

[<Fact>]
let ``a span of the compiler takes the place of the token`` () =
    Assert.Equal<(string * string) list>(
        [ "let", "Keyword"; " ", "Identifier"; "f", "Function"; " ", "Identifier"; "x", "LocalValue"; " ", "Identifier"; "=", "Operator"; " ", "Identifier"; "x", "LocalValue" ],
        parts "let f x = x" [| span 1 4 5 "Function"; span 1 6 7 "LocalValue"; span 1 10 11 "LocalValue" |]
    )

[<Fact>]
let ``a span can be in a string`` () =
    Assert.Equal<(string * string) list>(
        [ "printfn", "Identifier"; " ", "Identifier"; "\"n=", "String"; "%d", "Printf"; "\"", "String"; " ", "Identifier"; "1", "Number" ],
        parts "printfn \"n=%d\" 1" [| span 1 11 13 "Printf" |]
    )

[<Fact>]
let ``lines are 1-based and columns count from the start of the line`` () =
    let code = "open System\nlet s = String.Empty"
    let result = parts code [| span 2 8 14 "ReferenceType"; span 1 5 11 "Namespace" |]
    Assert.Contains(("System", "Namespace"), result)
    Assert.Contains(("String", "ReferenceType"), result)

[<Fact>]
let ``spans out of the code and overlaps are not used`` () =
    let code = "let a = b"
    let result = parts code [| span 1 4 5 "LocalValue"; span 1 4 9 "Function"; span 2 0 3 "Function"; span 1 8 40 "Property" |]
    Assert.Contains(("a", "LocalValue"), result)
    Assert.Contains(("b", "Property"), result)
    Assert.DoesNotContain(result, fun (_, kind) -> kind = "Function")
    Assert.Equal(code, result |> List.map fst |> String.concat "")

[<Fact>]
let ``each kind with a color has classifications`` () =
    Assert.NotEmpty Coloring.kinds
    for kind in Coloring.kinds do
        Assert.NotEmpty(Coloring.classifications kind)

    Assert.Empty(Coloring.classifications "Value")
    Assert.Equal<string list>([ "FSharp.Function"; "method name" ], Coloring.classifications "Function")

[<Fact>]
let ``the input box gives the names as offsets, also names that overlap after an edit`` () =
    let code = "List.map f"
    let text (p: Coloring.Part) = code.Substring(p.Start, p.Length), (if isNull p.Kind then string p.Token else p.Kind)

    let result =
        Coloring.partsOf code.Length (tokenize code) [| struct (0, 4, "Module"); struct (2, 6, "Function"); struct (9, 12, "Function") |]
        |> Array.map text
        |> List.ofArray

    // The second name starts in the first one: its rest has its color. The last name ends after the text.
    Assert.Equal<(string * string) list>(
        [ "List", "Module"; ".m", "Function"; "ap", "Identifier"; " ", "Identifier"; "f", "Function" ],
        result
    )

[<Fact>]
let ``offsets of names count the lines of CRLF text`` () =
    let code = "let a = 1\r\nf a"
    Assert.Equal<struct (int * int * string)[]>([| struct (11, 12, "Function") |], Coloring.offsets code [| span 2 0 1 "Function" |])

[<Fact>]
let ``a function with the span of its full name keeps the color of its last part`` () =
    // FCS can give List.map the span 0-8, over the span 0-4 of the module.
    Assert.Equal<(string * string) list>(
        [ "List", "Module"; ".", "Operator"; "map", "Function" ],
        parts "List.map" [| span 1 0 8 "Function"; span 1 0 4 "Module" |]
    )
