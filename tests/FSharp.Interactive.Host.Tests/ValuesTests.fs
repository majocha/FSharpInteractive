module FSharp.Interactive.Host.Tests.ValuesTests

open System
open System.Collections.Generic
open Xunit

open FSharp.Interactive.Host

type Shape =
    | Circle of float
    | Rect of width: float * height: float
    | Empty

type Point = { X: int; Y: int }

type Person(name: string, age: int) =
    member _.Name = name
    member _.Age = age

let preview (value: 'T) = Values.preview (box value) typeof<'T>

[<Fact>]
let ``primitives are F# literals`` () =
    Assert.Equal("42", preview 42)
    Assert.Equal("1.5", preview 1.5)
    Assert.Equal("2.0", preview 2.0)
    Assert.Equal("nan", preview nan)
    Assert.Equal("3L", preview 3L)
    Assert.Equal("1.5M", preview 1.5M)
    Assert.Equal("'q'", preview 'q')
    Assert.Equal("\"a\\tb\"", preview "a\tb")
    Assert.Equal("true", preview true)
    Assert.Equal("()", preview ())

[<Fact>]
let ``F# shapes`` () =
    Assert.Equal("{ X = 1; Y = 2 }", preview { X = 1; Y = 2 })
    Assert.Equal("Circle 1.5", preview (Circle 1.5))
    Assert.Equal("Rect (1.0, 2.5)", preview (Rect(1.0, 2.5)))
    Assert.Equal("Empty", preview Empty)
    Assert.Equal("Some (Circle 1.0)", preview (Some(Circle 1.0)))
    Assert.Equal("Some 3", preview (Some 3))
    Assert.Equal("None", preview (None: int option))
    Assert.Equal("Some (1, \"a\")", preview (Some(1, "a")))
    Assert.Equal("[1; 2; 3]", preview [ 1; 2; 3 ])
    Assert.Equal("[|1; 2|]", preview [| 1; 2 |])
    Assert.Equal("(1, \"a\")", preview (1, "a"))
    Assert.Equal("struct (1, 2)", preview (struct (1, 2)))
    Assert.Equal("map [(1, \"one\")]", preview (Map [ 1, "one" ]))
    Assert.Equal("set [1; 2]", preview (set [ 2; 1 ]))
    Assert.Equal("Ok 1", preview (Ok 1: Result<int, string>))
    Assert.Equal("{| A = 1 |}", preview {| A = 1 |})
    Assert.Equal("<fun>", preview (fun (x: int) -> x))

[<Fact>]
let ``long collections end with an ellipsis`` () =
    Assert.Equal("[1; 2; 3; 4; 5; 6; 7; 8; …]", preview [ 1..100 ])

[<Fact>]
let ``lazy sequences are not enumerated for a preview`` () =
    let mutable enumerated = false
    let s = seq { enumerated <- true; yield 1 }
    Assert.Equal("seq [ … ]", preview s)
    Assert.False enumerated

[<Fact>]
let ``objects show their properties`` () =
    Assert.Equal("Person { Name = \"Ada\"; Age = 36 }", preview (Person("Ada", 36)))

[<Fact>]
let ``type names`` () =
    Assert.Equal("int list", TypeNames.format typeof<int list>)
    Assert.Equal("(int -> int) list", TypeNames.format typeof<(int -> int) list>)
    Assert.Equal("int * string", TypeNames.format typeof<int * string>)
    Assert.Equal("Map<string, int>", TypeNames.format typeof<Map<string, int>>)
    Assert.Equal("int[]", TypeNames.format typeof<int[]>)
    Assert.Equal("int -> string", TypeNames.format typeof<int -> string>)
    Assert.Equal("Dictionary<string, int list>", TypeNames.format typeof<Dictionary<string, int list>>)
    Assert.Equal("{| A: int |}", TypeNames.format (({| A = 1 |}).GetType()))

[<Fact>]
let ``rows of a record and paging of long lists`` () =
    let registry = Values.Registry()
    let info = Values.describe registry "p" (box { X = 1; Y = 2 }) typeof<Point> null
    Assert.True(info.handle > 0)
    let rows = Values.children registry (box { X = 1; Y = 2 }) typeof<Point>
    Assert.Equal<string[]>([| "X"; "Y" |], rows |> Array.map _.name)

    let long = [ 1..250 ]
    let list = Values.describe registry "xs" (box long) typeof<int list> null
    Assert.Equal(250, list.count)
    let page = Values.children registry (box long) typeof<int list>
    Assert.Equal(101, page.Length)
    Assert.Equal("more", page[100].kind)

    match registry.TryGet page[100].handle with
    | ValueSome(struct (rest, t)) ->
        let next = Values.children registry rest t
        Assert.Equal("[100]", next[0].name)
    | ValueNone -> failwith "no handle for the rest"

[<Fact>]
let ``tables of records`` () =
    let rows = [ { X = 1; Y = 2 }; { X = 3; Y = 4 } ]
    let registry = Values.Registry()
    let info = Values.describe registry "rows" (box rows) typeof<Point list> null
    Assert.True info.tabular
    let table = Values.table (box rows) typeof<Point list> 1000
    Assert.Equal<string[]>([| "X"; "Y" |], table.columns)
    Assert.Equal<string[]>([| "3"; "4" |], table.rows[1])
    Assert.Equal(2, table.total)
