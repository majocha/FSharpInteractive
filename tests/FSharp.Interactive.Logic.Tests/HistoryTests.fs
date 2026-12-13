module FSharp.Interactive.Logic.Tests.HistoryTests

open System
open System.IO
open Xunit
open FSharp.Interactive.Logic.History

let private historyOf (entries: string list) =
    let h = History(100)

    for e in entries do
        h.Add e

    h

[<Fact>]
let ``Add removes an older duplicate and trims the end`` () =
    let h = historyOf [ "a"; "b"; "a  " ]
    Assert.Equal<string list>([ "b"; "a" ], List.ofSeq h.Entries)

[<Fact>]
let ``Add ignores blank input`` () =
    let h = historyOf [ "a"; ""; "   " ]
    Assert.Equal<string list>([ "a" ], List.ofSeq h.Entries)

[<Fact>]
let ``Add keeps at most capacity entries`` () =
    let h = History(2)
    h.Add "a"
    h.Add "b"
    h.Add "c"
    Assert.Equal<string list>([ "b"; "c" ], List.ofSeq h.Entries)

[<Fact>]
let ``Previous walks back to the oldest entry`` () =
    let h = historyOf [ "a"; "b" ]
    Assert.Equal(Some "b", h.Previous "")
    Assert.True(h.IsNavigating)
    Assert.Equal(Some "a", h.Previous "b")
    Assert.Equal(None, h.Previous "a")

[<Fact>]
let ``Previous with typed text finds entries that start with it`` () =
    let h = historyOf [ "let x = 1"; "printfn \"x\""; "let y = 2" ]
    Assert.Equal(Some "let y = 2", h.Previous "let")
    Assert.Equal(Some "let x = 1", h.Previous "let y = 2")
    Assert.Equal(None, h.Previous "let x = 1")

[<Fact>]
let ``Next skips entries without the prefix and returns the draft at the end`` () =
    let h = historyOf [ "let x = 1"; "printfn \"x\""; "let y = 2" ]
    h.Previous "let" |> ignore
    h.Previous "let y = 2" |> ignore
    Assert.Equal(Some "let y = 2", h.Next())
    Assert.Equal(Some "let", h.Next())
    Assert.False(h.IsNavigating)
    Assert.Equal(None, h.Next())

[<Fact>]
let ``Next without navigation returns None`` () =
    Assert.Equal(None, (historyOf [ "a" ]).Next())

[<Fact>]
let ``StopNavigating starts a new search from the newest entry`` () =
    let h = historyOf [ "ab"; "ac" ]
    Assert.Equal(Some "ac", h.Previous "a")
    Assert.Equal(Some "ab", h.Previous "ac")
    h.StopNavigating()
    Assert.False(h.IsNavigating)
    Assert.Equal(Some "ac", h.Previous "a")

[<Fact>]
let ``Encode escapes newlines and backslashes`` () =
    Assert.Equal(@"a\\b\nc", History.Encode "a\\b\r\nc")
    Assert.Equal(@"x\\n", History.Encode @"x\n")

[<Fact>]
let ``Decode reverses Encode`` () =
    for text in [ "plain"; "a\\b"; "line1" + Environment.NewLine + "line2"; @"c:\new\n"; "\\" ] do
        Assert.Equal(text, History.Decode(History.Encode text))

[<Fact>]
let ``Save and Load round trip`` () =
    let dir = Path.Combine(Path.GetTempPath(), "fsi-history-tests-" + Guid.NewGuid().ToString("N"))
    let path = Path.Combine(dir, "sub", "history.txt")

    try
        let h = historyOf [ "let x = 1"; "let f () =" + Environment.NewLine + "    @\"c:\\temp\"" ]
        h.Save path
        Assert.Equal(2, File.ReadAllLines(path).Length)

        let loaded = History(100)
        loaded.Load path
        Assert.Equal<string list>(List.ofSeq h.Entries, List.ofSeq loaded.Entries)

        let small = History(1)
        small.Load path
        Assert.Equal<string list>([ "let f () =" + Environment.NewLine + "    @\"c:\\temp\"" ], List.ofSeq small.Entries)
    finally
        if Directory.Exists dir then Directory.Delete(dir, true)

[<Fact>]
let ``Load of a missing file keeps the entries`` () =
    let h = historyOf [ "a" ]
    h.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt"))
    Assert.Equal<string list>([ "a" ], List.ofSeq h.Entries)
