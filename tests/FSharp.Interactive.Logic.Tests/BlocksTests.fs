module FSharp.Interactive.Logic.Tests.BlocksTests

open Xunit
open FSharp.Interactive.Logic

let private find (lines: string list) caret = Blocks.find (Array.ofList lines) caret

[<Fact>]
let ``let with an indented body`` () =
    let lines = [ "let f x ="; "    x + 1"; ""; "let y = 2" ]
    Assert.Equal(Some(0, 1), find lines 0)
    Assert.Equal(Some(0, 1), find lines 1)
    Assert.Equal(Some(3, 3), find lines 3)

[<Fact>]
let ``caret on a blank line between blocks`` () =
    Assert.Equal(None, find [ "let x = 1"; ""; "let y = 2" ] 1)

[<Fact>]
let ``caret out of range`` () =
    Assert.Equal(None, find [ "let x = 1" ] -1)
    Assert.Equal(None, find [ "let x = 1" ] 1)

[<Fact>]
let ``attributes and comments above a declaration join it`` () =
    let lines = [ "let a = 1"; ""; "// doc"; "[<Literal>]"; "let X = 1"; ""; "let b = 2" ]
    Assert.Equal(Some(2, 4), find lines 4)
    Assert.Equal(Some(2, 4), find lines 2)
    Assert.Equal(Some(2, 4), find lines 3)

[<Fact>]
let ``comment directly below a declaration belongs to the next one`` () =
    let lines = [ "let a = 1"; "// about b"; "let b = 2" ]
    Assert.Equal(Some(0, 0), find lines 0)
    Assert.Equal(Some(1, 2), find lines 2)

[<Fact>]
let ``pipeline continuation at column 0 belongs to the block above`` () =
    let lines = [ "let r ="; "    [1; 2]"; "|> List.sum"; "let z = 0" ]
    Assert.Equal(Some(0, 2), find lines 2)
    Assert.Equal(Some(0, 2), find lines 0)

[<Fact>]
let ``closing bracket at column 0 belongs to the block above`` () =
    Assert.Equal(Some(0, 2), find [ "foo ("; "    1"; ")" ] 2)

[<Fact>]
let ``and, with, else continue a declaration`` () =
    Assert.Equal(Some(0, 2), find [ "type A ="; "    | X of B"; "and B = int" ] 2)
    Assert.Equal(Some(0, 2), find [ "try"; "    f ()"; "with _ -> ()" ] 0)
    Assert.Equal(Some(0, 3), find [ "if a then"; "    1"; "else"; "    2" ] 3)

[<Fact>]
let ``blank lines inside an indented body`` () =
    let lines = [ "let f () ="; "    let a = 1"; ""; "    a"; ""; "let g = 1" ]
    Assert.Equal(Some(0, 3), find lines 3)
    Assert.Equal(Some(0, 3), find lines 0)
    Assert.Equal(Some(5, 5), find lines 5)

[<Fact>]
let ``comment at column 0 after a body starts a new block`` () =
    Assert.Equal(Some(0, 1), find [ "let f () ="; "    1"; "// note"; "let g = 1" ] 0)

[<Fact>]
let ``directives are blocks of their own`` () =
    Assert.Equal(Some(1, 1), find [ "let a = 1"; "#r \"nuget: Foo\""; "open Foo" ] 1)

[<Fact>]
let ``interpolated string at column 0 starts a new block`` () =
    let lines = [ "let x = 1"; "$\"x = {x}\""; "@\"c:\\temp\"" ]
    Assert.Equal(Some(0, 0), find lines 0)
    Assert.Equal(Some(1, 1), find lines 1)
    Assert.Equal(Some(2, 2), find lines 2)

[<Fact>]
let ``text at column 0 in a string belongs to the block`` () =
    let q = "\"\"\""
    let lines = [ "let a = 1"; $"let sql = {q}"; "select *"; ""; "from t"; $"{q}"; "let b = 2" ]

    for caret in 1..5 do
        Assert.Equal(Some(1, 5), find lines caret)

    Assert.Equal(Some(0, 0), find lines 0)
    Assert.Equal(Some(6, 6), find lines 6)

[<Fact>]
let ``code after a string that ends at column 0 belongs to the block`` () =
    let lines = [ "printfn \"%s\" ("; "    @\"a"; "b\")"; "let c = 1" ]
    Assert.Equal(Some(0, 2), find lines 0)
    Assert.Equal(Some(0, 2), find lines 2)

[<Fact>]
let ``text at column 0 in a comment belongs to the block`` () =
    let lines = [ "let f x ="; "    (* a note"; "let me explain"; "    *)"; "    x"; "let y = 2" ]
    Assert.Equal(Some(0, 4), find lines 0)
    Assert.Equal(Some(0, 4), find lines 2)

[<Fact>]
let ``a string without an end does not take the code below it`` () =
    let lines = [ "let a = \"open"; "let b = 1"; "let c = 2" ]
    Assert.Equal(Some(0, 0), find lines 0)
    Assert.Equal(Some(1, 1), find lines 1)

[<Fact>]
let ``nextCodeLine skips blank lines`` () =
    let lines = [| "let a = 1"; ""; "  "; "let b = 2" |]
    Assert.Equal(3, Blocks.nextCodeLine lines 0)
    Assert.Equal(1, Blocks.nextCodeLine [| "a"; "b" |] 0)

[<Fact>]
let ``nextCodeLine stays on the last line at the end`` () =
    Assert.Equal(1, Blocks.nextCodeLine [| "a"; "" |] 0)
    Assert.Equal(0, Blocks.nextCodeLine [| "a" |] 0)
