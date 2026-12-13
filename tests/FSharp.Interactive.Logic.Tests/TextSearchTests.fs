module FSharp.Interactive.Logic.Tests.TextSearchTests

open Xunit
open FSharp.Interactive.Logic.TextSearch

[<Fact>]
let ``matches ignore case and do not overlap`` () =
    Assert.Equal<int[]>([| 0; 8 |], matches 100 "Let" "let x = let y")
    Assert.Equal<int[]>([| 0; 2 |], matches 100 "aa" "aaaa")
    Assert.Equal<int[]>([| 0 |], matches 1 "a" "aaaa")
    Assert.Empty(matches 100 "" "abc")
    Assert.Empty(matches 100 "x" "")

[<Fact>]
let ``an offset is in the last piece that starts at or before it`` () =
    let starts = [| 0; 5; 9 |]
    Assert.Equal(struct (0, 3), locate starts 3)
    Assert.Equal(struct (1, 0), locate starts 5)
    Assert.Equal(struct (2, 4), locate starts 13)
    Assert.Equal(struct (-1, 0), locate [| 2 |] 1)

[<Fact>]
let ``steps go round the ends`` () =
    Assert.Equal(0, step 3 -1 true)
    Assert.Equal(2, step 3 -1 false)
    Assert.Equal(0, step 3 2 true)
    Assert.Equal(2, step 3 0 false)
    Assert.Equal(-1, step 0 0 true)
    Assert.Equal("No results", status 0 -1 1000)
    Assert.Equal("2 of 5", status 5 1 1000)
    Assert.Equal("1 of 1000+", status 1000 0 1000)
