module FSharp.Interactive.Logic.Tests.TranscriptTests

open System
open System.Collections.Generic
open Xunit
open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic.Transcript

let private value name handle : ValueInfo =
    { name = name; typeName = "float list"; text = "[1.0; 2.0]"; handle = handle; kind = "list"; count = 2; tabular = false; chartable = true; image = false; code = "[1.0; 2.0]"; codeNeedsType = false }

let private result: ExecuteResult =
    {
        success = true
        cancelled = false
        diagnostics = [||]
        error = Unchecked.defaultof<_>
        echo = "val xs: float list = [1.0; 2.0]"
        values = [| value "xs" 7 |]
        elapsedMilliseconds = 12.5
        workingDirectory = @"C:\work"
        outputSequence = 3L
        colors = [| { line = 1; startColumn = 4; endColumn = 6; kind = "ReferenceType" } |]
    }

let private cell number code : SavedCell =
    {
        number = number
        code = code
        path = null
        firstLine = 0
        lastLine = 0
        state = "Succeeded"
        started = DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Local)
        output = [| { text = "\x1b[0mhello\n"; error = false } |]
        result = result
        children = Dictionary()
        tables = Dictionary()
        charts = Dictionary()
        images = Dictionary()
    }

[<Fact>]
let ``a transcript goes through JSON unchanged`` () =
    let c = cell 1 "let xs = [ 1.0; 2.0 ]"
    c.charts[7] <- { ys = [| 1.0; Double.NaN |]; xs = null; total = 2 }
    c.children[7] <- [| value "[0]" 8 |]
    c.images[9] <- { data = [| 0x89uy; 0x50uy; 0x4Euy; 0x47uy |]; width = 2; height = 1 }
    let t = { version = 0; saved = DateTime(2026, 12, 13, 11, 0, 0, DateTimeKind.Local); cells = [| c; { cell 2 "1 + 1" with result = Unchecked.defaultof<_> } |]; notebook = true; name = "Data"; options = null; scripts = [| @"C:\a.fsx" |] }

    let back = (deserialize (serialize t)).Value

    Assert.Equal(currentVersion, back.version)
    Assert.Equal(t.saved, back.saved)
    Assert.True(back.notebook)
    Assert.Equal("Data", back.name)
    Assert.Null(back.options)
    Assert.Equal<string[]>([| @"C:\a.fsx" |], back.scripts)
    Assert.Equal(2, back.cells.Length)
    let b = back.cells[0]
    Assert.Equal(c.code, b.code)
    Assert.Equal(c.started, b.started)
    Assert.Equal("hello\n", b.output.[0].text.Substring 4)
    Assert.Equal(result.echo, b.result.echo)
    Assert.Equal(7, b.result.values.[0].handle)
    Assert.Equal("ReferenceType", b.result.colors.[0].kind)
    Assert.Equal(6, b.result.colors.[0].endColumn)
    Assert.True(Double.IsNaN b.charts[7].ys.[1])
    Assert.Null(b.charts[7].xs)
    Assert.Equal("[0]", b.children[7].[0].name)
    Assert.Equal<byte[]>(c.images[9].data, b.images[9].data)
    Assert.Equal(2, b.images[9].width)
    Assert.True(isNull (box back.cells[1].result))

[<Fact>]
let ``only the newest cells are kept`` () =
    let t = { version = 0; saved = DateTime.Now; cells = [| for i in 1 .. maxCells + 5 -> cell i "1" |]; notebook = false; name = null; options = null; scripts = null }
    let back = (deserialize (serialize t)).Value
    Assert.Equal(maxCells, back.cells.Length)
    Assert.Equal(6, back.cells.[0].number)

[<Fact>]
let ``other text is not a transcript`` () =
    Assert.True((deserialize "not json").IsNone)
    Assert.True((deserialize """{"version": 99, "cells": []}""").IsNone)
    Assert.True((deserialize "null").IsNone)

[<Fact>]
let ``the file is in the solution's .vs folder`` () =
    Assert.Equal(@"C:\src\App\.vs\App\FSharpInteractive\transcript.json", fileFor @"C:\src\App\App.slnx" null @"C:\D")
    Assert.Equal(@"C:\src\App\.vs\App\FSharpInteractive\transcript-2.json", fileForSession @"C:\src\App\App.slnx" null @"C:\D" 2)

[<Fact>]
let ``an open folder has its transcripts in its own .vs folder`` () =
    Assert.Equal(@"C:\scripts\.vs\FSharpInteractive\transcript.json", fileFor null @"C:\scripts" @"C:\D")
    Assert.Equal(@"C:\scripts\.vs\FSharpInteractive\transcript-1.json", fileForSession "" @"C:\scripts" @"C:\D" 1)

[<Fact>]
let ``without a solution or a folder the file is in the data folder`` () =
    Assert.Equal(@"C:\D\transcript.json", fileFor null null @"C:\D")
    Assert.Equal(@"C:\D\transcript-3.json", fileForSession "" "" @"C:\D" 3)

[<Fact>]
let ``the experimental instance has its own data folder`` () =
    Assert.Equal("Exp", rootSuffix [| "devenv.exe"; "/RootSuffix"; "Exp"; "/Log" |])
    Assert.Equal("Exp", rootSuffix [| "devenv.exe"; "-rootsuffix"; "Exp" |])
    Assert.Equal("", rootSuffix [| "devenv.exe"; @"C:\src\App.slnx" |])
    Assert.Equal("", rootSuffix [| "devenv.exe"; "/rootsuffix" |])
    Assert.Equal("", rootSuffix [| "devenv.exe"; "/rootsuffix"; @"..\x" |])
    Assert.Equal(@"C:\L\FSharpInteractive", dataFolder @"C:\L" "")
    Assert.Equal(@"C:\L\FSharpInteractive\Exp", dataFolder @"C:\L" "Exp")

[<Fact>]
let ``the source still has the code`` () =
    let file = "let a = 1\r\nlet f x =\r\n    x + 1\r\nlet b = 2\r\n"
    Assert.True(originMatches file 2 3 "let f x =\n    x + 1")
    Assert.True(originMatches file 2 3 "x + 1")
    Assert.False(originMatches file 2 3 "let f x =\n    x + 2")
    Assert.False(originMatches file 4 9 "let b = 2")
    Assert.False(originMatches file 0 1 "let a = 1")

[<Fact>]
let ``a transcript from before notebook mode reads as not a notebook`` () =
    let back = (deserialize """{"version":1,"saved":"2026-12-13T10:00:00","cells":[]}""").Value
    Assert.False(back.notebook)
