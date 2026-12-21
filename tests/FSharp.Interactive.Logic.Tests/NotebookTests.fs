module FSharp.Interactive.Logic.Tests.NotebookTests

open Newtonsoft.Json.Linq
open Xunit
open FSharp.Interactive.Logic.Notebook

let private cell number code =
    { Number = number; Code = code; Origin = null; Output = ""; Result = ""; Error = None }

[<Fact>]
let ``a notebook has a title, then the cells with their outputs`` () =
    let json =
        write
            "F# Interactive session"
            [ { cell 1 "let xs = [ 1; 2 ]\r\nprintfn \"hi\"" with Output = "hi\r\n"; Result = "val xs: int list = [1; 2]" }
              { cell 2 "1 / 0" with Origin = "Demo.fsx:5"; Error = Some("DivideByZeroException", "Attempted to divide by zero.") } ]

    let nb = JObject.Parse json
    Assert.Equal(4, int nb["nbformat"])
    Assert.Equal(".net-fsharp", string nb["metadata"].["kernelspec"].["name"])
    let cells = nb["cells"] :?> JArray
    Assert.Equal(3, cells.Count)
    Assert.Equal("markdown", string cells[0].["cell_type"])

    let first = cells[1]
    Assert.Equal("cell-1", string first["id"])
    Assert.Equal<string list>([ "let xs = [ 1; 2 ]\n"; "printfn \"hi\"" ], [ for s in first["source"] -> string s ])
    Assert.Equal("stream", string first["outputs"].[0].["output_type"])
    Assert.Equal("hi", string first["outputs"].[0].["text"].[0])
    Assert.Equal("val xs: int list = [1; 2]", string first["outputs"].[1].["data"].["text/plain"].[0])

    let second = cells[2]
    Assert.Equal("// Demo.fsx:5\n", string second["source"].[0])
    Assert.Equal("error", string second["outputs"].[0].["output_type"])
    Assert.Equal("DivideByZeroException", string second["outputs"].[0].["ename"])

[<Fact>]
let ``a run ends at a cell that fails or that the user stops`` () =
    Assert.Equal(None, whyRunEnds false false)
    Assert.Equal(Some "Not run: a cell above failed.", whyRunEnds true false)
    // The code can end with an error, or without one, before the Stop gets to it.
    Assert.Equal(Some "Not run: the run was stopped.", whyRunEnds true true)
    Assert.Equal(Some "Not run: the run was stopped.", whyRunEnds false true)

[<Fact>]
let ``a cell is stale when a cell above it ran later`` () =
    // Cells 1 2 3 ran in order; then the first one ran again (4).
    Assert.Equal<bool[]>([| false; true; true |], stale [| 4; 2; 3 |])
    Assert.Equal<bool[]>([| false; false; false |], stale [| 1; 2; 3 |])
    // A cell that does not count is never stale, and does not make others stale.
    Assert.Equal<bool[]>([| false; false; true |], stale [| 5; -1; 3 |])
    // Run again in order: nothing is stale.
    Assert.Equal<bool[]>([| false; false |], stale [| 4; 5 |])
