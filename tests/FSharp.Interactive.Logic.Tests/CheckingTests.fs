module FSharp.Interactive.Logic.Tests.CheckingTests

open Xunit
open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic.Checking

let private d severity code (l1, c1) (l2, c2) : Diagnostic =
    { severity = severity; message = "m"; code = code; fileName = "stdin.fsx"; startLine = l1; startColumn = c1; endLine = l2; endColumn = c2 }

[<Fact>]
let ``nothing while the input is unfinished`` () =
    Assert.Empty(shown "let f x =" [| d "error" 10 (1, 0) (1, 9) |])
    Assert.Empty(shown "" [| d "error" 39 (1, 0) (1, 1) |])

[<Fact>]
let ``errors first, then warnings; no info`` () =
    let ds = [| d "warning" 20 (1, 0) (1, 3); d "info" 3370 (1, 0) (1, 1); d "error" 1 (2, 4) (2, 5); d "error" 39 (1, 4) (1, 5) |]
    Assert.Equal<int list>([ 39; 1; 20 ], shown "let a = b\nlet c = 1" ds |> Array.map _.code |> List.ofArray)

[<Fact>]
let ``spans count lines and columns, with CRLF`` () =
    let text = "let a = 1\r\nlet b = a + \"s\""
    Assert.Equal(struct (23, 26), span text (d "error" 1 (2, 12) (2, 15)))
    Assert.Equal(struct (4, 5), span text (d "error" 39 (1, 4) (1, 5)))

[<Fact>]
let ``empty spans get one character`` () =
    Assert.Equal(struct (4, 5), span "let a = 1" (d "error" 1 (1, 4) (1, 4)))
    // At the end: the last character.
    Assert.Equal(struct (7, 8), span "let a = " (d "error" 1 (1, 9) (1, 9)))

[<Fact>]
let ``past the end stays in the text`` () =
    Assert.Equal(struct (8, 9), span "let a = 1" (d "error" 1 (5, 0) (6, 3)))

[<Fact>]
let ``the summary names the first and counts the rest`` () =
    Assert.Equal(Some "FS0039: m", summary [| d "error" 39 (1, 0) (1, 1) |])
    Assert.Equal(Some "FS0039: m (and 1 more)", summary [| d "error" 39 (1, 0) (1, 1); d "warning" 20 (1, 0) (1, 1) |])
    Assert.Equal(None, summary [||])

[<Fact>]
let ``the summary leaves out the suggested names`` () =
    let e = { d "error" 39 (1, 0) (1, 1) with message = "The value or constructor 'tax' is not defined. Maybe you want one of the following:\n   tan\n   task" }
    Assert.Equal(Some "FS0039: The value or constructor 'tax' is not defined.", summary [| e |])
    Assert.Equal("FS0039: The value or constructor 'tax' is not defined. Maybe you want one of the following:\n   tan\n   task", describe e)
