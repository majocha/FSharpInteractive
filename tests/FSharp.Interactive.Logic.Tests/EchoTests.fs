module FSharp.Interactive.Logic.Tests.EchoTests

open System
open Xunit
open FSharp.Interactive.Logic.Echo

let private nl = Environment.NewLine

[<Fact>]
let ``split cuts one item per declaration`` () =
    let items = split "val x: int = 1\nval it: unit = ()\ntype T =\n  | A\n  | B\n"

    Assert.Equal<EchoItem list>(
        [ { Text = "val x: int = 1"; ValueName = "x" }
          { Text = "val it: unit = ()"; ValueName = "it" }
          { Text = "type T =" + nl + "  | A" + nl + "  | B"; ValueName = null } ],
        items
    )

[<Fact>]
let ``split of blank echo is empty`` () =
    Assert.Empty(split "")
    Assert.Empty(split "  \r\n")

[<Fact>]
let ``val it unit stays, dimmed, as the sign that the code finished`` () =
    Assert.Equal<string list>([ "val it: unit = ()" ], split "val it: unit = ()\r\n" |> List.map _.Text)
    Assert.Equal(Note, kind "val it: unit = ()")

[<Fact>]
let ``split keeps a non-unit it`` () =
    Assert.Equal<EchoItem list>([ { Text = "val it: int = 3"; ValueName = "it" } ], split "val it: int = 3")

[<Fact>]
let ``split handles CRLF, trailing spaces and empty lines in an item`` () =
    let items = split "val xs: int list =  \r\n  [1; 2]\r\n\r\n  [3]\r\nval y: int = 2"

    Assert.Equal<EchoItem list>(
        [ { Text = "val xs: int list =" + nl + "  [1; 2]" + nl + "" + nl + "  [3]"; ValueName = "xs" }
          { Text = "val y: int = 2"; ValueName = "y" } ],
        items
    )

[<Fact>]
let ``value names`` () =
    let name text = (List.exactlyOne (split text)).ValueName
    Assert.Equal("count", name "val mutable count: int = 0")
    Assert.Equal("f", name "val inline f: x: int -> int")
    Assert.Equal("g", name "val g<'T> : 'T -> 'T")
    Assert.Equal("my value", name "val ``my value``: int = 1")
    Assert.Equal("h", name "val private h: int = 1")
    Assert.Null(name "module M = begin end")

[<Fact>]
let ``elapsed formats`` () =
    Assert.Equal("<1 ms", elapsed 0.4)
    Assert.Equal("12 ms", elapsed 12.4)
    Assert.Equal("999 ms", elapsed 999.4)
    Assert.Equal("1.3 s", elapsed 1300.0)
    Assert.Equal("59.9 s", elapsed 59940.0)
    Assert.Equal("1 min 0 s", elapsed 60000.0)
    Assert.Equal("2 min 5 s", elapsed 125000.0)

[<Fact>]
let ``reset asks only when the session has much to lose`` () =
    Assert.Equal(None, resetQuestion 0 0.0)
    Assert.Equal(None, resetQuestion 9 29999.0)
    Assert.True((resetQuestion 10 100.0).Value.Contains "the values of 10 cells that ran for 100 ms")
    Assert.True((resetQuestion 1 45000.0).Value.Contains "the values of 1 cell that ran for 45.0 s")
    Assert.Equal(None, debugResetQuestion 9 100.0)
    Assert.True((debugResetQuestion 12 100.0).Value.EndsWith "Reset the session and attach the debugger?")

[<Fact>]
let ``the Clear question counts the cells`` () =
    Assert.True((clearQuestion 1).StartsWith "The transcript has 1 cell that is not saved.")
    Assert.True((clearQuestion 3).StartsWith "The transcript has 3 cells that are not saved.")
    Assert.True((clearQuestion 3).EndsWith "Clear the transcript?")

[<Fact>]
let ``origin uses an en dash for a range`` () =
    Assert.Equal("Script.fsx:12\u201318", origin @"C:\scripts\Script.fsx" 12 18)

[<Fact>]
let ``origin of a single line has no range`` () =
    Assert.Equal("Script.fsx:12", origin @"C:\scripts\Script.fsx" 12 12)

[<Fact>]
let ``summary keeps a short first line`` () =
    Assert.Equal("let x = 1", summary 20 "  let x = 1  ")
    Assert.Equal("", summary 20 "")
    Assert.Equal("", summary 20 null)

[<Fact>]
let ``summary marks more lines and truncates long lines`` () =
    Assert.Equal("let f () = \u2026", summary 40 "let f () =\r\n    1")
    Assert.Equal("hello wor\u2026", summary 10 "hello world, long")
    Assert.Equal("0123456789", summary 10 "0123456789")

[<Fact>]
let ``kind colors declarations only`` () =
    Assert.Equal(EchoKind.Code, kind "val x: int = 1")
    Assert.Equal(EchoKind.Code, kind "type Person =")
    Assert.Equal(EchoKind.Code, kind "[<Struct>]")
    Assert.Equal(EchoKind.Note, kind "Real: 00:00:00.006, CPU: 00:00:00.000, GC gen0: 0, gen1: 0, gen2: 0")
    Assert.Equal(EchoKind.Note, kind "--> Timing now on")
    Assert.Equal(EchoKind.Prose, kind "Builds a new collection whose elements are the results of applying")
    Assert.Equal(EchoKind.Prose, kind "Description:")
    Assert.Equal(EchoKind.Prose, kind "valid: not a declaration")

[<Fact>]
let ``split hides the script that #r nuget loads`` () =
    let echo =
        String.concat "\n"
            [ @"[Loading C:\Users\u\.packagemanagement\nuget\Cache\9debe71da159075763f597fd271d7a90793243ed42eff9e1c351e0705167d141.fsx]"
              "--> Referenced 'C:\\x\\Lib.dll'"
              "module FSI_0002.9debe71da159075763f597fd271d7a90793243ed42eff9e1c351e0705167d141"
              // The module name starts with a capital letter when the hash starts with a letter.
              "module FSI_0003.Bd8f75c70c7008ae93033a751e726062339dd8fff273b15418be95572621b1e0"
              "val x: int = 1" ]

    Assert.Equal<string list>([ "--> Referenced 'C:\\x\\Lib.dll'"; "val x: int = 1" ], split echo |> List.map _.Text)
    Assert.Equal(EchoKind.Note, kind "[Loading C:\\x\\Lib.fsx]")

[<Fact>]
let ``savedAt says the day in words when it can`` () =
    let now = DateTime(2026, 12, 13, 10, 0, 0)
    Assert.Equal("today at 09:41", savedAt now (DateTime(2026, 12, 13, 9, 41, 0)))
    Assert.Equal("yesterday at 18:03", savedAt now (DateTime(2026, 12, 12, 18, 3, 0)))
    Assert.Equal("on 1 Nov 2026 at 07:05", savedAt now (DateTime(2026, 11, 1, 7, 5, 0)))

[<Fact>]
let ``stack frames with a file`` () =
    let text =
        String.concat "\r\n"
            [ "System.DivideByZeroException: Attempted to divide by zero."
              @"   at FSI_0003.Lib.divide(Int32 a, Int32 b) in E:\s\Lib.fsx:line 7"
              @"   at <StartupCode$FSI_0004>.$FSI_0004.main@() in E:\s\Demo.fsx:line 12"
              "   at System.Reflection.MethodBaseInvoker.InterpretedInvoke_Method(Object obj, IntPtr* args)" ]

    let frames = stackFrames text
    Assert.Equal(2, frames.Length)
    Assert.Equal({ Method = "Lib.divide"; Path = @"E:\s\Lib.fsx"; Line = 7 }, frames[0])
    Assert.Equal({ Method = "(top level)"; Path = @"E:\s\Demo.fsx"; Line = 12 }, frames[1])
    Assert.Empty(stackFrames null)

[<Fact>]
let ``split leaves out the empty lines between items`` () =
    let echo = "--> Referenced 'A.dll'\n\nmodule FSI_0002.Bd8f75c70c7008ae93033a751e726062339dd8fff273b15418be95572621b1e0\n\n--> Referenced 'B.dll'\n"
    Assert.Equal<string list>([ "--> Referenced 'A.dll'"; "--> Referenced 'B.dll'" ], split echo |> List.map _.Text)

[<Fact>]
let ``letBinding makes code that you can paste`` () =
    let nl = Environment.NewLine
    Assert.Equal("let answer: int = 42", letBinding "answer" "int" "42")
    Assert.Equal("let xs = [1; 2; 3]", letBinding "xs" "" "[1; 2; 3]")
    Assert.Equal("let ``my value``: string = \"a\"", letBinding "my value" "string" "\"a\"")
    // More than one line: the value goes under the binding, indented.
    Assert.Equal(
        $"let ada: Person ={nl}    {{ Name = \"Ada\"{nl}      Age = 36 }}",
        letBinding "ada" "Person" "{ Name = \"Ada\"\r\n  Age = 36 }"
    )
    // An element of a collection has no name.
    Assert.Equal("{ Name = \"Ada\" }", letBinding "[0]" "Person" "{ Name = \"Ada\" }")

[<Fact>]
let ``letBindings makes a binding for each value, and a comment for a value without code`` () =
    let nl = Environment.NewLine
    Assert.Equal(
        $"let a = 1{nl}// f: int -> int (no F# code for this value){nl}let none: int option = None",
        letBindings [ "a", "int", "1", false; "f", "int -> int", null, false; "it", "unit", "()", false; "none", "int option", "None", true ]
    )
    // A binding of more than one line: an empty line between the bindings.
    Assert.Equal(
        $"let a = 1{nl}{nl}let xs ={nl}    [ 1{nl}      2 ]",
        letBindings [ "a", "int", "1", false; "xs", "int list", "[ 1\n  2 ]", false ]
    )
