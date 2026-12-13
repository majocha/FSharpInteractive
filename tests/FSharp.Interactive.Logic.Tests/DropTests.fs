module FSharp.Interactive.Logic.Tests.DropTests

open System
open System.Text
open Xunit
open FSharp.Interactive.Logic.Drop

[<Fact>]
let ``each kind of file gets its directive`` () =
    Assert.Equal(Insert "#load @\"C:\\a\\b.fsx\"", action @"C:\a\b.fsx")
    Assert.Equal(Insert "#r @\"C:\\a\\B.DLL\"", action @"C:\a\B.DLL")
    Assert.Equal(LoadProject @"C:\a\p.fsproj", action @"C:\a\p.fsproj")
    Assert.Equal(Insert "@\"C:\\data.csv\"", action @"C:\data.csv")

[<Fact>]
let ``several files make lines; several data files make a list`` () =
    let projects, text = plan [| @"C:\a.fsx"; @"C:\p.fsproj"; @"C:\b.dll" |]
    Assert.Equal<string[]>([| @"C:\p.fsproj" |], projects)
    Assert.Equal("#load @\"C:\\a.fsx\"\n#r @\"C:\\b.dll\"", text)
    Assert.Equal("[ @\"C:\\x.csv\"; @\"C:\\y.csv\" ]", snd (plan [| @"C:\x.csv"; @"C:\y.csv" |]))
    Assert.Null(snd (plan [| @"C:\p.fsproj" |]))

[<Fact>]
let ``Solution Explorer items give their paths`` () =
    let strings = "{guid}|C:\\p\\p.fsproj|C:\\p\\Script.fsx\000{guid}|C:\\p\\p.fsproj|C:\\p\\Lib.fs\000\000"
    let header = Array.zeroCreate<byte> 20
    BitConverter.GetBytes(20).CopyTo(header, 0)
    BitConverter.GetBytes(1).CopyTo(header, 16)
    let data = Array.append header (Encoding.Unicode.GetBytes strings)
    Assert.Equal<string[]>([| @"C:\p\Script.fsx"; @"C:\p\Lib.fs" |], projectItems data)
    Assert.Empty(projectItems [| 1uy |])

[<Fact>]
let ``the drop says what it does`` () =
    Assert.Equal("#load a.fsx", describe [| @"C:\a.fsx" |])
    Assert.Equal("Load p.fsproj into F# Interactive", describe [| @"C:\p.fsproj" |])
    Assert.Equal("Put the path of d.csv in the input box", describe [| @"C:\d.csv" |])
    Assert.Equal("Load 1 project, and put 2 files in the input box", describe [| @"C:\p.fsproj"; @"C:\a.fsx"; @"C:\b.dll" |])
