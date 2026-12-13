module FSharp.Interactive.Logic.Tests.ScriptCellsTests

open Xunit
open FSharp.Interactive.Logic.ScriptCells

let private lines (text: string) = text.Replace("\r\n", "\n").Split('\n')

[<Fact>]
let ``a marker is a line comment that starts with %%`` () =
    Assert.Equal(Some "", markerTitle "// %%")
    Assert.Equal(Some "Load the data", markerTitle "  //%% Load the data ")
    Assert.Equal(Some "[markdown]", markerTitle "// %% [markdown]")
    Assert.Equal(None, markerTitle "/// %% a documentation comment")
    Assert.Equal(None, markerTitle "let x = 1 // %%")
    Assert.Equal(None, markerTitle "// 100 %% done")

[<Fact>]
let ``a script without markers has no cells`` () =
    Assert.Empty(cells (lines "let x = 1\nx + 1"))
    Assert.False(hasMarkers (lines "let x = 1"))

[<Fact>]
let ``each marker starts a cell, without the blank lines around the code`` () =
    let script = lines "// %% One\nlet a = 1\n\n// %% Two\n\nlet b = a + 1\nb\n\n"
    let all = cells script
    Assert.Equal(2, all.Length)
    Assert.Equal({ Marker = 0; First = 1; Last = 1; Title = "One" }, all[0])
    Assert.Equal({ Marker = 3; First = 5; Last = 6; Title = "Two" }, all[1])

[<Fact>]
let ``the code before the first marker is a cell only when it has code`` () =
    let withCode = cells (lines "#r \"nuget: Foo\"\n// %%\nlet a = 1")
    Assert.Equal(2, withCode.Length)
    Assert.Equal({ Marker = -1; First = 0; Last = 0; Title = "" }, withCode[0])

    let onlyComments = cells (lines "// A script\n\n// %%\nlet a = 1")
    Assert.Equal(1, onlyComments.Length)
    Assert.Equal(2, onlyComments[0].Marker)

[<Fact>]
let ``a cell of comments has no code`` () =
    let script = lines "// %% [markdown]\n// Some text\n// %%\nlet a = 1\n// %%\n"
    let all = cells script
    Assert.False(hasCode script all[0])
    Assert.True(hasCode script all[1])
    Assert.False(hasCode script all[2])
    Assert.True(all[2].Last < all[2].First)

[<Fact>]
let ``the cell at a line`` () =
    let all = cells (lines "let x = 1\n// %%\nlet a = 1\n\n// %%\nlet b = 2")
    Assert.Equal(Some 0, at all 0)
    Assert.Equal(Some 1, at all 1)
    Assert.Equal(Some 1, at all 3)
    Assert.Equal(Some 2, at all 5)

    let noPreamble = cells (lines "\n// %%\nlet a = 1")
    Assert.Equal(None, at noPreamble 0)
    Assert.Equal(Some 0, at noPreamble 2)

[<Fact>]
let ``the next line after a run is the code of the next cell that has code`` () =
    let script = lines "// %%\nlet a = 1\n// %%\n\nlet b = 2\n// %% [markdown]\n// text\n// %%\nb\n// %%"
    let all = cells script
    Assert.Equal(Some 4, nextLine script all 0)
    Assert.Equal(Some 8, nextLine script all 1)
    Assert.Equal(None, nextLine script all 3)
