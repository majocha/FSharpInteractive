module FSharp.Interactive.Host.Tests.SessionTests

open System
open System.Diagnostics
open System.IO
open System.Threading
open Xunit

open FSharp.Interactive.Protocol
open FSharp.Interactive.Host.Tests.Harness

type SessionTests(fixture: SessionFixture) =
    let s = fixture.Get

    interface IClassFixture<SessionFixture>

    [<Fact>]
    member _.``an expression binds it and is echoed``() =
        let r = s.Run "1 + 1"
        Assert.True(r.success, sprintf "%A" r)
        Assert.Equal("2", (s.Value(r, "it")).text)
        Assert.Contains("val it: int = 2", r.echo)

    [<Fact>]
    member _.``let bindings come back as values with types``() =
        let r = s.Run "let xs = [1; 2; 3]"
        let xs = s.Value(r, "xs")
        Assert.Equal("int list", xs.typeName)
        Assert.Equal(3, xs.count)
        let rows = wait (s.Expand xs.handle)
        Assert.Equal<string[]>([| "[0]"; "[1]"; "[2]" |], rows |> Array.map _.name)

    [<Fact>]
    member _.``types declared in the session expand``() =
        let r = s.Run "type P = { X: int; Name: string }\nlet p = { X = 1; Name = \"a\" }"
        Assert.True(r.success, sprintf "%A" r.diagnostics)
        Assert.Contains("type P", r.echo)
        let p = s.Value(r, "p")
        Assert.Equal("P", p.typeName)
        let rows = wait (s.Expand p.handle)
        Assert.Equal<string[]>([| "X"; "Name" |], rows |> Array.map _.name)

    [<Fact>]
    member _.``the result has the compiler's colors of the code``() =
        let r = s.Run "let colorF x = x + 1\nlet colorY = colorF 2\nprintfn \"%d\" colorY"
        Assert.True(r.success, sprintf "%A" r.diagnostics)
        let has line startColumn kind =
            r.colors |> Array.exists (fun c -> c.line = line && c.startColumn = startColumn && c.kind = kind)
        Assert.True(has 1 4 "Function", sprintf "%A" r.colors)
        Assert.True(has 2 13 "Function", sprintf "%A" r.colors)
        Assert.True(has 3 9 "Printf", sprintf "%A" r.colors)
        // A plain value keeps the color of the text.
        Assert.False(r.colors |> Array.exists (fun c -> c.kind = "Value"))

    [<Fact>]
    member _.``the check for colors does not resolve packages again``() =
        let code = "#r \"nuget: A\"\n  #i @\"nuget: ./p\"\n#r \"lib.dll\"\nlet x = 1"
        Assert.Equal("\n\n#r \"lib.dll\"\nlet x = 1", FSharp.Interactive.Host.Session.withoutPackageDirectives code)

    [<Fact>]
    member _.``colors come from the session as it was before the code ran``() =
        s.Run "let colorM x = x" |> ignore
        // After the run, colorM is an int. In the code, the first colorM is still the function.
        let r = s.Run "let colorA = colorM 1\nlet colorM = 5"
        Assert.True(r.success, sprintf "%A" r.diagnostics)
        Assert.Contains(r.colors, fun c -> c.line = 1 && c.startColumn = 13 && c.kind = "Function")

    [<Fact>]
    member _.``a compile error is a diagnostic, not an exception``() =
        let r = s.Run "let y = undefinedThing + 1"
        Assert.False r.success
        Assert.True(isNull (box r.error))
        let d = Assert.Single(r.diagnostics |> Array.filter (fun d -> d.severity = "error"))
        Assert.Equal(39, d.code)
        Assert.Equal(1, d.startLine)
        Assert.Equal(8, d.startColumn)

    [<Fact>]
    member _.``an exception is reported with its message``() =
        // A bare `failwith "boom"` is a value restriction error, as in dotnet fsi.
        let r = s.Run "(failwith \"boom\" : unit)"
        Assert.False r.success
        Assert.Equal("boom", r.error.message)
        Assert.Contains("boom", r.error.text)

    [<Fact>]
    member _.``code sent from a file reports diagnostics in the file``() =
        let dir = Path.GetTempPath()
        let path = Path.Combine(dir, "Script.fsx")
        let r = s.RunFrom("let a = 1\nlet b = nope", path, 10, dir)
        let d = r.diagnostics |> Array.find (fun d -> d.severity = "error")
        Assert.Equal(path, d.fileName)
        Assert.Equal(11, d.startLine)

    [<Fact>]
    member _.``code sent from a file sees its folder``() =
        let dir = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\')
        let r = s.RunFrom("let here = __SOURCE_DIRECTORY__", Path.Combine(dir, "Script.fsx"), 1, dir)
        Assert.True(r.success, sprintf "%A" r.diagnostics)
        let escaped = dir.Replace("\\", "\\\\")
        Assert.Equal("\"" + escaped + "\"", (s.Value(r, "here")).text)
        Assert.Equal(dir, r.workingDirectory.TrimEnd('\\'))

    [<Fact>]
    member _.``the fsi object is there``() =
        let r = s.Run "fsi.PrintWidth"
        Assert.True(r.success, sprintf "%A" r.diagnostics)

    [<Fact>]
    member _.``completion sees the session's bindings``() =
        s.Run "let myCompletionValue = 42" |> ignore
        let list = wait (s.Complete { code = "myComp"; line = 0; column = 6 })
        Assert.Contains("myCompletionValue", list.items |> Array.map _.label)

        let members = wait (s.Complete { code = "List."; line = 0; column = 5 })
        let map = members.items |> Array.find (fun i -> i.label = "map")
        Assert.Equal("method", map.kind)
        let detail = wait (s.CompletionDetail { listId = members.listId; index = map.index })
        Assert.Contains("map", detail.signature)
        Assert.False(String.IsNullOrWhiteSpace detail.documentation, "no documentation for List.map")

    [<Fact>]
    member _.``a language service request that is cancelled before it starts does not run``() =
        use cancelled = new CancellationTokenSource()
        cancelled.Cancel()
        let check = s.CheckWith("let x: int = \"text\"", cancelled.Token)
        Assert.Throws<Tasks.TaskCanceledException>(fun () -> wait check |> ignore) |> ignore
        // The next request runs.
        let result = wait (s.Check "let x: int = \"text\"")
        Assert.NotEmpty result.diagnostics

    [<Fact>]
    member _.``quick info``() =
        let info = wait (s.QuickInfo { code = "List.map id [1]"; line = 0; column = 6 })
        Assert.Contains("map", info.signature)
        Assert.Equal(5, info.startColumn)
        Assert.Equal(8, info.endColumn)

    [<Fact>]
    member _.``check reports type errors as you type``() =
        let ds = (wait (s.Check "let x: int = \"s\"")).diagnostics
        Assert.Contains(ds, fun d -> d.code = 1)

    [<Fact>]
    member _.``check knows the session's bindings``() =
        s.Run "let checkedBinding = 41" |> ignore
        Assert.Empty((wait (s.Check "checkedBinding + 1")).diagnostics)
        let ds = (wait (s.Check "checkedBinding + \"a\"")).diagnostics
        Assert.Contains(ds, fun d -> d.severity = "error" && d.startLine = 1)

    [<Fact>]
    member _.``check gives the colors of the input's names``() =
        s.Run "let coloredFunction x = x + 1" |> ignore
        let result = wait (s.Check "coloredFunction 1 |> printfn \"%d\"\nList.map")
        let kindAt line column = result.colors |> Array.tryFind (fun c -> c.line = line && c.startColumn = column) |> Option.map _.kind
        // A function of the session, a printf format, a module and its function.
        Assert.Equal(Some "Function", kindAt 1 0)
        Assert.Contains(result.colors, fun c -> c.line = 1 && c.kind = "Printf")
        Assert.Contains(result.colors, fun c -> c.line = 2 && c.startColumn = 0 && c.endColumn = 4 && c.kind = "Module")
        // The span of `map` is 5-8 or, after other checks in the session, 0-8 (Coloring.offsets).
        Assert.Contains(result.colors, fun c -> c.line = 2 && c.endColumn = 8 && c.kind = "Function")

    [<Fact>]
    member _.``variables list the bindings``() =
        s.Run "let listedVariable = \"v\"" |> ignore
        let vars = wait (s.Variables())
        let v = vars |> Array.find (fun v -> v.name = "listedVariable")
        Assert.Equal("string", v.typeName)

    [<Fact>]
    member _.``a relative package source becomes a full path``() =
        let code = "#i \"nuget: feed\"\n#i \"nuget: https://example.org/v3/index.json\"\n#i \"nuget: C:\\\\feed\"\nlet x = 1"
        let result = FSharp.Interactive.Host.Session.absolutePackageSources @"C:\work\scripts" code
        Assert.Equal("#i \"nuget: C:/work/scripts/feed\"\n#i \"nuget: https://example.org/v3/index.json\"\n#i \"nuget: C:\\\\feed\"\nlet x = 1", result)

    [<Fact>]
    member _.``a WinForms window stays alive between cells``() =
        let shown =
            s.Run
                "let form = new System.Windows.Forms.Form(Text = \"Test\", ShowInTaskbar = false)\nform.Show()\nlet mutable ticks = 0\nlet timer = new System.Windows.Forms.Timer(Interval = 10)\ntimer.Tick.Add(fun _ -> ticks <- ticks + 1)\ntimer.Start()"

        Assert.True(shown.success, sprintf "%A" shown)
        // Between cells the session dispatches window messages: the timer ticks.
        System.Threading.Thread.Sleep 400
        let r = s.Run "let ticked = ticks > 3\ntimer.Stop()\nform.Close()"
        Assert.True(r.success, sprintf "%A" r)
        Assert.Equal("true", (s.Value(r, "ticked")).text)

    [<Fact>]
    member _.``a form that always draws again does not stop the next cell``() =
        // Each Paint asks for the next one, so the thread always has a window message.
        let shown =
            s.Run
                "let mutable paints = 0\nlet drawing = new System.Windows.Forms.Form(Text = \"Test\", ShowInTaskbar = false)\ndrawing.Paint.Add(fun _ -> paints <- paints + 1; drawing.Invalidate())\ndrawing.Show()"

        Assert.True(shown.success, sprintf "%A" shown)
        System.Threading.Thread.Sleep 200

        let next =
            s.Execute { code = "let painted = paints > 1\ndrawing.Close()"; sourcePath = null; startLine = 0; directory = null; debugBreak = false }

        Assert.True(next.Wait 10000, "the next cell did not start")
        Assert.Equal("true", (s.Value(next.Result, "painted")).text)

    [<Fact>]
    member _.``a Bitmap and PNG bytes are images``() =
        let r =
            s.Run
                "let bmp = new System.Drawing.Bitmap(40, 20)\nlet png = (use m = new System.IO.MemoryStream() in bmp.Save(m, System.Drawing.Imaging.ImageFormat.Png); m.ToArray())\nlet notImage = [| 1uy; 2uy; 3uy |]"

        Assert.True(r.success, sprintf "%A" r)
        let bmp = s.Value(r, "bmp")
        Assert.True bmp.image
        let picture = wait (s.Image bmp.handle)
        Assert.Equal((40, 20), (picture.width, picture.height))
        Assert.Equal(0x89uy, picture.data[0])
        let png = s.Value(r, "png")
        Assert.True png.image
        Assert.Equal<byte[]>(picture.data, (wait (s.Image png.handle)).data)
        Assert.False (s.Value(r, "notImage")).image

    [<Fact>]
    member _.``a byte array shows as a hex table``() =
        let r = s.Run "let bytes = System.Text.Encoding.ASCII.GetBytes \"Hello, F# Interactive!\""
        let v = s.Value(r, "bytes")
        Assert.True v.tabular
        let t = wait (s.Table v.handle)
        Assert.Equal<string[]>([| "Offset"; "Bytes"; "Text" |], t.columns)
        Assert.Equal(2, t.total)
        Assert.Equal<string[]>([| "00000000"; "48 65 6C 6C 6F 2C 20 46 23 20 49 6E 74 65 72 61"; "Hello, F# Intera" |], t.rows[0])
        Assert.Equal<string[]>([| "00000010"; "63 74 69 76 65 21"; "ctive!" |], t.rows[1])

    [<Fact>]
    member _.``a string that does not end leaves the session working``() =
        let broken = s.Run "let unfinished = \"abc"
        Assert.False broken.success
        let comment = s.Run "(* a comment that does not end"
        Assert.False comment.success
        let r = s.Run "let afterBroken = 1 + 1"
        Assert.True(r.success, sprintf "%A" r)
        Assert.Equal("2", (s.Value(r, "afterBroken")).text)

    [<Fact>]
    member _.``tables of records``() =
        let r = s.Run "type R = { A: int; B: string }\nlet rs = [ { A = 1; B = \"x\" }; { A = 2; B = \"y\" } ]"
        let rs = s.Value(r, "rs")
        Assert.True rs.tabular
        let t = wait (s.Table rs.handle)
        Assert.Equal<string[]>([| "A"; "B" |], t.columns)
        Assert.Equal<string[]>([| "2"; "y" |], t.rows[1])

    [<Fact>]
    member _.``variables keep their handles``() =
        s.Run "let keptRecord = {| A = 1 |}" |> ignore
        let handleOf () = (wait (s.Variables()) |> Array.find (fun v -> v.name = "keptRecord")).handle
        let first = handleOf ()
        Assert.True(first > 0)
        Assert.Equal(first, handleOf ())

    [<Fact>]
    member _.``expanding a seq that never yields times out``() =
        let r = s.Run "let neverYields = Seq.initInfinite (fun _ -> 0) |> Seq.filter (fun x -> x < 0)"
        let v = s.Value(r, "neverYields")
        let watch = Stopwatch.StartNew()
        let rows = wait (s.Expand v.handle)
        Assert.True(watch.ElapsedMilliseconds < 10000L, $"took {watch.ElapsedMilliseconds} ms")
        let row = Assert.Single rows
        Assert.Contains("timed out", row.text)
        // The session still answers.
        let after = s.Run "1 + 2"
        Assert.Equal("3", (s.Value(after, "it")).text)

/// Interrupts get a session of their own: an aborted submission must not disturb the other tests.
type InterruptTests() =

    [<Fact>]
    member _.``an endless loop can be interrupted and the session goes on``() =
        let s = TestSession()
        s.Run "do ()" |> ignore
        let running = s.Execute { code = "while true do ()"; sourcePath = null; startLine = 0; directory = null; debugBreak = false }
        Thread.Sleep 1500
        Assert.True((s.Interrupt()).interrupted)
        let watch = Stopwatch.StartNew()
        let r = wait running
        Assert.True(r.cancelled, sprintf "%A" r)
        Assert.True(watch.ElapsedMilliseconds < 5000L, $"interrupt took {watch.ElapsedMilliseconds} ms")
        let after = s.Run "40 + 2"
        Assert.True(after.success, sprintf "%A" after)
        Assert.Equal("42", (s.Value(after, "it")).text)

    [<Fact>]
    member _.``an interrupt before the code starts stops the submission``() =
        // The session is still being created: the submission waits for it.
        let s = TestSession()
        let waiting = s.Execute { code = "let notRun = 1"; sourcePath = null; startLine = 0; directory = null; debugBreak = false }
        Assert.True((s.Interrupt()).interrupted)
        let r = wait waiting
        Assert.True(r.cancelled, sprintf "%A" r)
        // The interrupt was for that submission only.
        let after = s.Run "40 + 2"
        Assert.True(after.success, sprintf "%A" after)
        Assert.False((s.Run "notRun").success)

    [<Fact>]
    member _.``an interrupt stops the asyncs that the code started``() =
        let s = TestSession()
        s.Run "let mutable ticks = 0" |> ignore

        let code = "async { while true do ticks <- ticks + 1; do! Async.Sleep 5 } |> Async.Start\nwhile true do ()"
        let running = s.Execute { code = code; sourcePath = null; startLine = 0; directory = null; debugBreak = false }
        Thread.Sleep 1500
        Assert.True((s.Interrupt()).interrupted)
        Assert.True((wait running).cancelled)

        let ticks () = (s.Value(s.Run "ticks", "it")).text
        let first = ticks ()
        Thread.Sleep 300
        Assert.Equal(first, ticks ())
        Assert.NotEqual<string>("0", first)

    [<Fact>]
    member _.``an interrupt does not wait for the cancellation code of an async``() =
        let s = TestSession()
        s.Run "let mutable cancelled = false\nlet release = new System.Threading.ManualResetEventSlim()" |> ignore

        let code =
            "async {\n    use! _handler = Async.OnCancel(fun () -> cancelled <- true; release.Wait())\n    do! Async.Sleep 100000\n} |> Async.Start\nwhile true do ()"

        let running = s.Execute { code = code; sourcePath = null; startLine = 0; directory = null; debugBreak = false }
        Thread.Sleep 1500
        let stopping = Threading.Tasks.Task.Run(fun () -> s.Interrupt())
        Assert.True(stopping.Wait 5000, "the interrupt waits for the handler")
        Assert.True(running.Wait 5000, "the cell waits for the handler")
        Assert.True(running.Result.cancelled)

        // An async of the next cell does not get that cancellation, and the handler still runs.
        let after = s.Run "let answer = async { do! Async.Sleep 200\n                     return 42 } |> Async.RunSynchronously\nlet handled = cancelled"
        Assert.True(after.success, sprintf "%A" after)
        Assert.Equal("42", (s.Value(after, "answer")).text)
        Assert.Equal("true", (s.Value(after, "handled")).text)
        s.Run "release.Set()" |> ignore

    [<Fact>]
    member _.``nothing to interrupt``() =
        let s = TestSession()
        s.Run "do ()" |> ignore
        Assert.False((s.Interrupt()).interrupted)

type WindowReaderTests() =

    [<Fact>]
    member _.``a read without an answer does not end the input``() =
        let answers = Collections.Generic.Queue<string>([ null; "first"; null; "second" ])
        let reader = new FSharp.Interactive.Host.ConsoleCapture.WindowReader(fun () -> answers.Dequeue())
        Assert.Null(reader.ReadLine())
        Assert.Equal("first", reader.ReadLine())
        Assert.Equal(-1, reader.Read())
        Assert.Equal(int 's', reader.Read())
        Assert.Equal("econd", reader.ReadLine())

type LanguageVersionTests() =

    // The window gives --langversion of the folder's SDK when that SDK is older (SdkLanguage.fs).
    [<Fact>]
    member _.``the session uses the language version of an older SDK``() =
        let code = "type U = A | B\nlet isA = A.IsA"
        let older = TestSession([| "--langversion:8.0" |])
        let failed = older.Run code
        // The .Is* properties of union cases are F# 9.
        Assert.False(failed.success, sprintf "%A" failed)
        let current = TestSession()
        let passed = current.Run code
        Assert.True(passed.success, sprintf "%A" passed)

type SignatureHelpTests(fixture: SessionFixture) =
    let s = fixture.Get

    /// Signature help with the caret at the end of the code.
    let help (code: string) =
        let lines = code.Split('\n')
        wait (s.SignatureHelp { code = code; line = lines.Length - 1; column = lines[lines.Length - 1].Length })

    /// The label of the active signature, and the text of its active parameter.
    let active (code: string) =
        let r = help code
        Assert.False(isNull (box r), $"no signature help for {code}")
        let g = r.signatures[r.activeSignature]
        let p = g.parameters[r.activeParameter]
        g.label, g.label.Substring(p.start, p.length)

    interface IClassFixture<SessionFixture>

    [<Fact>]
    member _.``a method call gives its overloads and the argument at the caret``() =
        let r = help "System.String.Join(\", \", "
        Assert.True(r.signatures.Length > 3)
        Assert.Equal(1, r.activeParameter)
        Assert.All(r.signatures, fun g -> Assert.StartsWith("Join(", g.label))
        // The arguments start after the parenthesis.
        Assert.Equal(19, r.column)

    [<Fact>]
    member _.``a method call without arguments and without a closing parenthesis``() =
        let label, parameter = active "System.Math.Max("
        Assert.StartsWith("Max(val1: ", label)
        Assert.StartsWith("val1: ", parameter)
        Assert.DoesNotContain(": :", label)

    [<Fact>]
    member _.``a function application gives its curried parameters``() =
        Assert.Equal(("map (mapping: 'T -> 'U) (list: 'T list) : 'U list", "(mapping: 'T -> 'U)"), active "List.map ")
        Assert.Equal("(list: 'T list)", snd (active "List.map id "))
        // In the argument, the caret is still at that argument.
        Assert.Equal("(mapping: 'T -> 'U)", snd (active "List.map id"))

    [<Fact>]
    member _.``a function of the session``() =
        s.Run "let addTwo a b = a + b" |> ignore
        Assert.Equal(("addTwo (a: int) (b: int) : int", "(b: int)"), active "addTwo 1 ")

    [<Fact>]
    member _.``no signature help outside arguments``() =
        Assert.Null(box (help "let x = 1 "))
        // All the parameters have an argument.
        Assert.Null(box (help "List.map id [ 1 ] "))
