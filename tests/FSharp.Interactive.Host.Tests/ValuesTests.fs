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
let ``a float32 has only its own digits`` () =
    Assert.Equal("0.1f", preview 0.1f)
    Assert.Equal("3.14f", preview 3.14f)
    Assert.Equal("2.0f", preview 2.0f)
    Assert.Equal("1E+20f", preview 1e20f)
    Assert.Equal("nanf", preview nanf)
    Assert.Equal("-infinityf", preview -infinityf)
    Assert.Equal("[0.1f; 0.2f]", preview [ 0.1f; 0.2f ])
    Assert.Equal("0.1f", Values.code (box 0.1f) typeof<float32>)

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

[<Fact>]
let ``charts of numbers use the indexes as x`` () =
    let xs = [ 1.5; 2.0; -3.0 ]
    let registry = Values.Registry()
    Assert.True (Values.describe registry "xs" (box xs) typeof<float list> null).chartable
    let chart = Values.chart (box xs) typeof<float list> 1000
    Assert.Equal<float[]>([| 1.5; 2.0; -3.0 |], chart.ys)
    Assert.Null chart.xs
    Assert.Equal(3, chart.total)

[<Fact>]
let ``charts of pairs and maps use the first item as x`` () =
    let pairs = [| (1, 10L); (2, 20L) |]
    let chart = Values.chart (box pairs) typeof<(int * int64)[]> 1000
    Assert.Equal<float[]>([| 1.0; 2.0 |], chart.xs)
    Assert.Equal<float[]>([| 10.0; 20.0 |], chart.ys)
    let map = Map [ (3, 0.5m); (1, 0.25m) ]
    let registry = Values.Registry()
    Assert.True (Values.describe registry "map" (box map) typeof<Map<int, decimal>> null).chartable
    let fromMap = Values.chart (box map) typeof<Map<int, decimal>> 1000
    Assert.Equal<float[]>([| 1.0; 3.0 |], fromMap.xs)
    Assert.Equal<float[]>([| 0.25; 0.5 |], fromMap.ys)

[<Fact>]
let ``charts stop at the limit and other collections are not chartable`` () =
    let chart = Values.chart (box [| 1..100 |]) typeof<int[]> 10
    Assert.Equal(10, chart.ys.Length)
    Assert.Equal(100, chart.total)
    let registry = Values.Registry()
    Assert.False (Values.describe registry "s" (box [ "a" ]) typeof<string list> null).chartable
    Assert.False (Values.describe registry "n" (box 1.0) typeof<float> null).chartable

type Peano =
    | Z
    | S of Peano

[<Fact>]
let ``a deeply nested union preview stops`` () =
    let mutable n = Z

    for _ in 1..100_000 do
        n <- S n

    let text = preview n
    Assert.StartsWith("S (S (S (S …)))", text)
    Assert.True(text.Length < 300, text)

[<Fact>]
let ``a huge list is not counted to its end`` () =
    let registry = Values.Registry()
    let atCap = [ 1 .. Values.countCap ]
    Assert.Equal(Values.countCap, (Values.describe registry "a" (box atCap) typeof<int list> null).count)
    let huge = [ 1 .. 3_000_000 ]
    let watch = Diagnostics.Stopwatch.StartNew()
    let info = Values.describe registry "b" (box huge) typeof<int list> null
    Assert.Equal(-1, info.count)
    Assert.True(watch.ElapsedMilliseconds < 1000L, $"took {watch.ElapsedMilliseconds} ms")

[<Fact>]
let ``the same object keeps its handle`` () =
    let registry = Values.Registry()
    let p = { X = 1; Y = 2 }
    let first = Values.describe registry "p" (box p) typeof<Point> null
    let second = Values.describe registry "p" (box p) typeof<Point> null
    Assert.Equal(first.handle, second.handle)
    let other = Values.describe registry "q" (box { X = 1; Y = 2 }) typeof<Point> null
    Assert.NotEqual(first.handle, other.handle)

[<RequireQualifiedAccess>]
type Direction =
    | North
    | South

let code (value: 'T) = Values.code (box value) typeof<'T>

[<Fact>]
let ``code is the whole value as F#`` () =
    Assert.Equal("42", code 42)
    Assert.Equal("Some (-1)", code (Some -1))
    Assert.Equal("Rect (1.0, 2.5)", code (Rect(1.0, 2.5)))
    Assert.Equal("Direction.North", code Direction.North)
    Assert.Equal("{ X = 1; Y = 2 }", code { X = 1; Y = 2 })
    Assert.Equal("{| A = 1 |}", code {| A = 1 |})
    Assert.Equal("struct (1, \"a\")", code (struct (1, "a")))
    Assert.Equal("Map [(1, \"a\")]", code (Map [ 1, "a" ]))
    Assert.Equal("System.Collections.Generic.Dictionary(dict [(1, \"a\")])", code (Dictionary(dict [ 1, "a" ])))
    Assert.Equal("ResizeArray [1; 2]", code (ResizeArray [ 1; 2 ]))
    Assert.Equal("System.DateTime(1815, 12, 10)", code (DateTime(1815, 12, 10)))
    Assert.Equal("System.DateTime(2026, 12, 14, 9, 30, 0, System.DateTimeKind.Utc)", code (DateTime(2026, 12, 14, 9, 30, 0, DateTimeKind.Utc)))
    // Fractions of a second: the ticks, so that the value is the same.
    Assert.Equal("System.DateTime(638700000000000001L, System.DateTimeKind.Local)", code (DateTime(638700000000000001L, DateTimeKind.Local)))
    Assert.Equal("System.TimeSpan(0, 1, 30, 0)", code (TimeSpan.FromMinutes 90.0))
    // No limit of the preview: all the text and all the items.
    let long = String('x', 500)
    Assert.Equal("\"" + long + "\"", code long)
    Assert.Equal(20, (code [ for i in 1..20 -> Some i ]).Split("Some").Length - 1)

[<Fact>]
let ``code puts a long collection on lines`` () =
    // Short items share lines.
    let lines = (code [ 1..40 ]).Split('\n')
    Assert.True(lines.Length > 1)
    Assert.StartsWith("[ 1; 2; 3;", lines[0])
    Assert.StartsWith("  ", lines[1])
    Assert.EndsWith("39; 40 ]", lines[lines.Length - 1])
    Assert.All(lines, fun l -> Assert.True(l.Length <= 80, l))
    // Long items and the fields of a record get a line each.
    let people = [ for i in 1..3 -> {| Name = String('n', 25); Id = i |} ]
    Assert.Equal(3, (code people).Split('\n').Length)
    Assert.Equal(2, (code {| Name = String('n', 50); Other = String('o', 50) |}).Split('\n').Length)

[<Fact>]
let ``no code for a value that code cannot make`` () =
    Assert.Null(code (fun (x: int) -> x + 1))
    Assert.Null(code (Person("Ada", 36)))
    Assert.Null(code (seq { 1..3 }))
    Assert.Null(code (exn "boom"))
    Assert.Null(code (lazy 1))
    // Too long to be worth a paste.
    Assert.Null(code [ 1..100_000 ])
    // A record with a function in it.
    Assert.Null(code {| F = id<int> |})

[<Fact>]
let ``the limit of the code also counts values without characters`` () =
    Assert.Null(code (List.init 100_000 (fun _ -> ([]: int list))))
    Assert.Equal("[[]; []]", code [ ([]: int list); [] ])

    // Each level has the level below it two times: 2 to the power of 60 arrays.
    let nested = (box [| 1 |], [ 1..60 ]) ||> List.fold (fun level _ -> box [| level; level |])
    let making = System.Threading.Tasks.Task.Run(fun () -> code nested)
    Assert.True(making.Wait 5000, "the code of the nested arrays takes too long")
    Assert.Null making.Result

[<Fact>]
let ``code says when it needs its type`` () =
    let needs (value: 'T) = snd (Values.codeAndType (box value) typeof<'T>)
    Assert.False(needs 42)
    Assert.False(needs (Some 1))
    Assert.False(needs [ Circle 1.0 ])
    Assert.True(needs (None: int option))
    Assert.True(needs ([]: int list))
    Assert.True(needs (Ok 1: Result<int, string>))
    Assert.True(needs [ Some 1; None ])
