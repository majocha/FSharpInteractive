module FSharp.Interactive.Logic.Tests.TerminalTests

open System
open Xunit
open FSharp.Interactive.Logic.Terminal

let private text (line: Line) = line |> Array.map _.Text |> String.concat ""

let private lineTexts (t: TerminalText) = [ for l in t.Lines -> text l ]

let private write (s: string) =
    let t = TerminalText(100)
    t.Write(s, false)
    t

/// The style of the only segment of the current line.
let private currentStyle (t: TerminalText) =
    match t.Current with
    | [| s |] -> s.Style
    | segments -> failwithf "Expected one segment, got %A" segments

[<Fact>]
let ``newline completes a line`` () =
    let t = write "a\nb"
    Assert.Equal<string list>([ "a" ], lineTexts t)
    Assert.Equal("b", text t.Current)

[<Fact>]
let ``CRLF is one line break`` () =
    let t = write "a\r\nb\r\n"
    Assert.Equal<string list>([ "a"; "b" ], lineTexts t)
    Assert.True(t.Current.Length = 0)

[<Fact>]
let ``CR and LF in two writes are one line break`` () =
    let t = write "a\r"
    t.Write("\nb", false)
    Assert.Equal<string list>([ "a" ], lineTexts t)
    Assert.Equal("b", text t.Current)

[<Fact>]
let ``lone CR rewrites the line from its start`` () =
    let t = write "abc\rX"
    Assert.Empty(t.Lines)
    Assert.Equal("Xbc", text t.Current)

[<Fact>]
let ``progress bar with CR`` () =
    let t = write "10%"
    t.Write("\r", false)
    t.Write("50%", false)
    t.Write("\r100%\n", false)
    Assert.Equal<string list>([ "100%" ], lineTexts t)

[<Fact>]
let ``Flush applies a lone CR at the end`` () =
    let t = write "abc\r"
    t.Flush()
    t.Write("X", false)
    Assert.Equal("Xbc", text t.Current)

[<Fact>]
let ``backspace moves back one column`` () =
    Assert.Equal("ac", text (write "ab\bc").Current)
    Assert.Equal("xb", text (write "\b\bab\b\bx").Current)

[<Fact>]
let ``SGR basic and bright foreground colors`` () =
    Assert.Equal(Palette 1, (currentStyle (write "\x1b[31mred")).Foreground)
    Assert.Equal(Palette 7, (currentStyle (write "\x1b[37mx")).Foreground)
    Assert.Equal(Palette 8, (currentStyle (write "\x1b[90mx")).Foreground)
    Assert.Equal(Palette 15, (currentStyle (write "\x1b[97mx")).Foreground)

[<Fact>]
let ``SGR 256 colors and RGB`` () =
    Assert.Equal(Palette 200, (currentStyle (write "\x1b[38;5;200mx")).Foreground)
    Assert.Equal(Rgb 0x0A141E, (currentStyle (write "\x1b[38;2;10;20;30mx")).Foreground)
    Assert.Equal(Palette 4, (currentStyle (write "\x1b[48;5;4mx")).Background)

[<Fact>]
let ``SGR bold and reset`` () =
    let t = write "\x1b[1;32mA\x1b[0mB\x1b[mC"
    let segments = t.Current
    Assert.Equal(2, segments.Length)
    Assert.Equal("A", segments[0].Text)
    Assert.Equal({ plain with Bold = true; Foreground = Palette 2 }, segments[0].Style)
    Assert.Equal("BC", segments[1].Text)
    Assert.Equal(plain, segments[1].Style)

[<Fact>]
let ``escape sequence split across two writes`` () =
    let t = write "a\x1b[3"
    t.Write("2mb", false)
    Assert.Equal("ab", text t.Current)
    Assert.Equal(Palette 2, t.Current[1].Style.Foreground)

[<Fact>]
let ``other escape sequences are removed`` () =
    Assert.Equal("ab", text (write "a\x1b]0;title\ab").Current)
    Assert.Equal("ab", text (write "a\x1b[?25lb").Current)

[<Fact>]
let ``an OSC sequence without an end does not hide the output after it`` () =
    let t = write "a\n\x1b]0;title\nb\n"
    t.Write("c", false)
    Assert.Equal(3, t.Lines.Count)
    Assert.Equal("b", text t.Lines[2])
    Assert.Equal("c", text t.Current)

[<Fact>]
let ``a very long OSC sequence without an end is text`` () =
    let t = write "\x1b]0;"
    t.Write(String('x', 70000), false)
    Assert.True(t.LineCount > 60)

[<Fact>]
let ``an OSC sequence can come in parts`` () =
    let t = write "a\x1b]8;;https://example.org"
    Assert.Equal("a", text t.Current)
    t.Write("/page\x1b", false)
    t.Write("\\b", false)
    Assert.Equal("ab", text t.Current)

[<Fact>]
let ``error text has the error style`` () =
    let t = TerminalText(100)
    t.Write("e", true)
    Assert.True((currentStyle t).IsError)

[<Fact>]
let ``maxLines drops the oldest lines`` () =
    let t = TerminalText(2)
    t.Write("1\n2\n3\n4", false)
    Assert.Equal<string list>([ "2"; "3" ], lineTexts t)
    Assert.Equal(1, t.Dropped)
    Assert.Equal("4", text t.Current)

[<Fact>]
let ``PlainText joins lines without styles`` () =
    let t = write "\x1b[31ma\x1b[0m\nb"
    Assert.Equal("a" + Environment.NewLine + "b", t.PlainText)
    Assert.Equal(12L, t.TotalChars)

[<Fact>]
let ``PlainLines gives a range of lines, with the line being written as the last`` () =
    let t = write "\x1b[31ma\x1b[0m\nb\nc\nd"
    let nl = Environment.NewLine
    Assert.Equal(4, t.LineCount)
    Assert.Equal("a" + nl + "b", t.PlainLines(0, 2))
    Assert.Equal("c" + nl + "d", t.PlainLines(2, 10))
    Assert.Equal("a", t.PlainLines(-3, 1))
    Assert.Equal("", t.PlainLines(4, 2))

[<Fact>]
let ``LineCount does not count an empty line being written`` () =
    let t = write "a\nb\n"
    Assert.Equal(2, t.LineCount)
    Assert.Equal("a" + Environment.NewLine + "b", t.PlainLines(0, 5))

[<Fact>]
let ``empty write changes nothing`` () =
    let t = TerminalText(10)
    t.Write("", false)
    t.Write(null, false)
    Assert.True(t.IsEmpty)
    Assert.Equal(0, t.Version)

[<Fact>]
let ``chunks give the same lines when written again`` () =
    let t = TerminalText(100)
    t.Write("plain \x1b[1;31mbold red\x1b[0m and \x1b[38;2;10;20;30mrgb\x1b[0m\n", false)
    t.Write("an error\n", true)
    t.Write("\n50%\r100%", false)

    let copy = TerminalText(100)

    for struct (text, isError) in t.Chunks 100 do
        copy.Write(text, isError)

    Assert.Equal<Line list>(List.ofSeq t.Lines, List.ofSeq copy.Lines)
    Assert.Equal<Line>(t.Current, copy.Current)
    Assert.True(copy.Lines[1].[0].Style.IsError)

[<Fact>]
let ``chunks keep the last lines`` () =
    let t = TerminalText(100)

    for i in 1..10 do
        t.Write($"line {i}\n", false)

    let copy = TerminalText(100)

    for struct (text, isError) in t.Chunks 3 do
        copy.Write(text, isError)

    Assert.Equal<string list>([ "line 8"; "line 9"; "line 10" ], lineTexts copy)

[<Fact>]
let ``clear screen removes the output so far`` () =
    let t = TerminalText(100)
    t.Write("frame 1\nline\n", false)
    t.Write("\x1b[2J\x1b[Hframe 2\n", false)
    Assert.Equal<string list>([ "frame 2" ], lineTexts t)
    Assert.Equal(1, t.Clears)
    Assert.Equal(2, t.Dropped)

[<Fact>]
let ``cursor position moves in the current line`` () =
    let t = TerminalText(100)
    t.Write("abcdef\x1b[1;3HX", false)
    Assert.Equal("abXdef", text t.Current)

[<Fact>]
let ``a long line wraps at maxColumns`` () =
    let t = TerminalText(100, 4)
    t.Write("abcdefghij", false)
    Assert.Equal<string list>([ "abcd"; "efgh" ], lineTexts t)
    Assert.Equal("ij", text t.Current)

[<Fact>]
let ``a line of exactly maxColumns does not wrap before its line break`` () =
    let t = TerminalText(100, 4)
    t.Write("abcd\nx", false)
    Assert.Equal<string list>([ "abcd" ], lineTexts t)
    Assert.Equal("x", text t.Current)

[<Fact>]
let ``output without line breaks keeps only maxLines lines`` () =
    let t = TerminalText(3, 4)

    for _ in 1..100 do
        t.Write("x ", false)

    Assert.Equal(3, t.Lines.Count)
    Assert.Equal(200L, t.TotalChars)
    Assert.True(t.Dropped > 40)

[<Fact>]
let ``wrapped lines join again in plain text and chunks`` () =
    let t = TerminalText(100, 4)
    t.Write("abcdefghij\nk", false)
    let nl = Environment.NewLine
    Assert.Equal("abcdefghij" + nl + "k", t.PlainText)
    Assert.Equal("abcdefghij" + nl + "k", t.PlainLines(0, 10))

    let copy = TerminalText(100, 4)

    for struct (text, isError) in t.Chunks 100 do
        copy.Write(text, isError)

    Assert.Equal<string list>(lineTexts t, lineTexts copy)
    Assert.Equal("k", text copy.Current)

[<Fact>]
let ``Wraps tells the rows that continue, and Breaks counts the complete lines`` () =
    let t = TerminalText(100, 4)
    t.Write("abcdefghij\nk\nl", false)
    Assert.Equal<bool list>([ true; true; false; false ], [ for i in 0 .. t.Lines.Count - 1 -> t.Wraps i ])
    Assert.Equal(2, t.Breaks)

[<Fact>]
let ``Breaks counts the removed lines, and starts again after a clear`` () =
    let t = TerminalText(2, 4)
    t.Write("1\n2\n3\n4\n", false)
    Assert.Equal(4, t.Breaks)
    t.Write("\x1b[2Jx\n", false)
    Assert.Equal(1, t.Breaks)
