module FSharp.Interactive.Logic.Tests.SubmissionTests

open Xunit
open FSharp.Interactive.Logic.Submission

let private complete text = Assert.True(isComplete text, sprintf "Expected complete: %A" text)
let private incomplete text = Assert.False(isComplete text, sprintf "Expected incomplete: %A" text)

[<Fact>]
let ``blank input is not complete`` () =
    incomplete ""
    incomplete "   \n  "

[<Fact>]
let ``double semicolon always runs`` () =
    complete "let f x =;;"
    complete "let x = (1 +\n  2;;  "

[<Fact>]
let ``a single complete line runs`` () =
    complete "let x = 1"
    complete "printfn \"hi\""
    complete "List.reduce (*) [1; 2]"
    complete "typeof<int>"
    complete "let c = 'a'"
    complete "let x = 1 // note"

[<Fact>]
let ``open brackets, strings and comments continue`` () =
    incomplete "let x = (1 +"
    incomplete "let xs = [1;"
    incomplete "begin"
    incomplete "let s = \"abc"
    incomplete "let s = \"\"\"abc"
    incomplete "let x = 1 (* note"

[<Fact>]
let ``continuing keywords and operators at the end continue`` () =
    incomplete "let x ="
    incomplete "fun x ->"
    incomplete "if a then"
    incomplete "let x = 1 in"
    incomplete "match x with"
    incomplete "1 +"
    incomplete "xs |>"
    incomplete "a,"

[<Fact>]
let ``only comments is not complete`` () =
    incomplete "// note"

[<Fact>]
let ``multi-line input with an indented last line continues`` () =
    incomplete "let f x =\n    x + 1"
    incomplete "let f x =\r\n    x + 1"

[<Fact>]
let ``multi-line input with an unindented complete last line runs`` () =
    complete "let x =\n1"

[<Fact>]
let ``multi-line input ending with a blank line runs`` () =
    complete "let f x =\n    x + 1\n"
    complete "let f x =\n    x + 1\n    "

[<Fact>]
let ``blank last line does not run when a string or comment is open`` () =
    incomplete "let s = \"\"\"a\nb\n"
    incomplete "(* a\nb\n"

[<Fact>]
let ``stripDoubleSemicolon`` () =
    Assert.Equal("let x = 1", stripDoubleSemicolon "let x = 1;;  ")
    Assert.Equal("let x = 1", stripDoubleSemicolon "let x = 1 ;;")
    Assert.Equal("let x = 1", stripDoubleSemicolon "let x = 1  \n")
    Assert.True(endsWithDoubleSemicolon "x;; \n")

[<Fact>]
let ``indentAfter opens a block after = and block keywords`` () =
    Assert.Equal(4, indentAfter "let f x =")
    Assert.Equal(8, indentAfter "    if a then")
    Assert.Equal(4, indentAfter "match x with")
    Assert.Equal(8, indentAfter "    | A ->")
    Assert.Equal(4, indentAfter "foo (")
    Assert.Equal(4, indentAfter "let x = // note")

[<Fact>]
let ``indentAfter opens a block after [| and {| and [<`` () =
    Assert.Equal(4, indentAfter "let a = [|")
    Assert.Equal(4, indentAfter "let r = {|")
    Assert.Equal(4, indentAfter "[<")

[<Fact>]
let ``indentAfter keeps the indentation otherwise`` () =
    Assert.Equal(0, indentAfter "let x = 1")
    Assert.Equal(4, indentAfter "    x + 1")
    Assert.Equal(4, indentAfter "    ")
    Assert.Equal(0, indentAfter "")

[<Fact>]
let ``localDirective finds clear, quit and exit`` () =
    Assert.Equal(Some Clear, localDirective "#clear")
    Assert.Equal(Some Clear, localDirective "  #clear;;  ")
    Assert.Equal(Some Quit, localDirective "#quit;;")
    Assert.Equal(Some Quit, localDirective "#exit")
    Assert.Equal(None, localDirective "#clear\nlet x = 1")
    Assert.Equal(None, localDirective "#help")

[<Fact>]
let ``a pipeline step continues the last result`` () =
    Assert.Equal("it |> List.map f", pipelineStep "    |> List.map f")
    Assert.Equal("it |> List.map f\n    |> List.sum", pipelineStep "    |> List.map f\n    |> List.sum")
    Assert.Equal("it ||> Seq.zip", pipelineStep "||> Seq.zip")
    Assert.Equal("let x = 1 |> id", pipelineStep "let x = 1 |> id")
    Assert.Equal("  xs |> f", pipelineStep "  xs |> f")

[<Fact>]
let ``Enter after a final ;; runs`` () =
    Assert.True(endsWithRun "let x = 1;;" "")
    Assert.True(endsWithRun "let f x =\n    x + 1;;  " "\n")
    Assert.False(endsWithRun "let x = 1;;" "\nlet y = 2")
    Assert.False(endsWithRun "let x = 1" "")
    Assert.False(endsWithRun "let s = \";\"" "")
