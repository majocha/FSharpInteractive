/// Console output as a terminal shows it: ANSI colors (SGR), carriage return that rewrites the line
/// (progress bars), backspace. Other escape sequences are removed.
module FSharp.Interactive.Logic.Terminal

open System
open System.Text
open System.Collections.Generic

/// A color: the default, one of the 256 ANSI palette entries, or RGB (0xRRGGBB).
[<Struct>]
type Color =
    | Default
    | Palette of index: int
    | Rgb of rgb: int

[<Struct>]
type Style =
    {
        Foreground: Color
        Background: Color
        Bold: bool
        Italic: bool
        Underline: bool
        /// Text from the error stream.
        IsError: bool
    }

let plain = { Foreground = Default; Background = Default; Bold = false; Italic = false; Underline = false; IsError = false }

[<Struct>]
type Segment = { Text: string; Style: Style }

/// One line of output: runs of text with one style each.
type Line = Segment[]

let private applySgr (style: Style) (parameters: int list) =
    let rec go (s: Style) ps =
        match ps with
        | [] -> s
        | 0 :: rest -> go { plain with IsError = s.IsError } rest
        | 1 :: rest -> go { s with Bold = true } rest
        | 3 :: rest -> go { s with Italic = true } rest
        | 4 :: rest -> go { s with Underline = true } rest
        | 22 :: rest -> go { s with Bold = false } rest
        | 23 :: rest -> go { s with Italic = false } rest
        | 24 :: rest -> go { s with Underline = false } rest
        | 39 :: rest -> go { s with Foreground = Default } rest
        | 49 :: rest -> go { s with Background = Default } rest
        | 38 :: 5 :: n :: rest -> go { s with Foreground = Palette(n &&& 255) } rest
        | 48 :: 5 :: n :: rest -> go { s with Background = Palette(n &&& 255) } rest
        | 38 :: 2 :: r :: g :: b :: rest -> go { s with Foreground = Rgb(((r &&& 255) <<< 16) ||| ((g &&& 255) <<< 8) ||| (b &&& 255)) } rest
        | 48 :: 2 :: r :: g :: b :: rest -> go { s with Background = Rgb(((r &&& 255) <<< 16) ||| ((g &&& 255) <<< 8) ||| (b &&& 255)) } rest
        | n :: rest when n >= 30 && n <= 37 -> go { s with Foreground = Palette(n - 30) } rest
        | n :: rest when n >= 90 && n <= 97 -> go { s with Foreground = Palette(n - 90 + 8) } rest
        | n :: rest when n >= 40 && n <= 47 -> go { s with Background = Palette(n - 40) } rest
        | n :: rest when n >= 100 && n <= 107 -> go { s with Background = Palette(n - 100 + 8) } rest
        | _ :: rest -> go s rest

    go style (if parameters.IsEmpty then [ 0 ] else parameters)

let private colorCodes (foreground: bool) (color: Color) =
    match color with
    | Default -> []
    | Palette i -> [ (if foreground then 38 else 48); 5; i ]
    | Rgb v -> [ (if foreground then 38 else 48); 2; (v >>> 16) &&& 255; (v >>> 8) &&& 255; v &&& 255 ]

/// The SGR sequence that sets a style from nothing.
let sgr (style: Style) =
    let codes =
        [ 0
          if style.Bold then 1
          if style.Italic then 3
          if style.Underline then 4 ]
        @ colorCodes true style.Foreground
        @ colorCodes false style.Background

    "\x1b[" + String.Join(";", codes) + "m"

/// The most characters of an OSC sequence that wait for its end.
let private maxOsc = 65536

/// The output of one cell. Completed lines do not change; only the current (last) line can,
/// through carriage return and backspace.
///
/// A line longer than `maxColumns` continues in the next row: `Lines` are rows, and `Wraps` tells
/// which row continues without a line break. Reason: output without line breaks (`printf "x "`
/// in a loop) must not make one row without end. The row limit then applies, and the window
/// draws only the current row again at each update. The window joins the rows of a line.
type TerminalText(maxLines: int, ?maxColumns: int) =
    let maxColumns = defaultArg maxColumns 1000
    let lines = List<Line>()
    // continues[i]: line i wrapped, and the next line continues it without a line break.
    let continues = List<bool>()
    let current = List<struct (char * Style)>()
    let mutable column = 0
    let mutable style = plain
    let mutable errorStyle = { plain with IsError = true }
    let mutable dropped = 0
    let mutable clears = 0
    // Rows that ended with a line break, since the last clear.
    let mutable breaks = 0
    let mutable totalChars = 0L
    // An escape sequence split between two writes.
    let pending = StringBuilder()
    let mutable version = 0

    let segmentsOf (chars: List<struct (char * Style)>) : Line =
        if chars.Count = 0 then
            [||]
        else
            let result = List<Segment>()
            let sb = StringBuilder()
            let mutable runStyle = (let struct (_, s) = chars[0] in s)

            for struct (c, s) in chars do
                if s <> runStyle then
                    result.Add { Text = sb.ToString(); Style = runStyle }
                    sb.Clear() |> ignore
                    runStyle <- s

                sb.Append c |> ignore

            result.Add { Text = sb.ToString(); Style = runStyle }
            result.ToArray()

    let newLine (wrapped: bool) =
        lines.Add(segmentsOf current)
        continues.Add wrapped

        if not wrapped then
            breaks <- breaks + 1
        current.Clear()
        column <- 0

        if lines.Count > maxLines then
            lines.RemoveAt 0
            continues.RemoveAt 0
            dropped <- dropped + 1

    let put (c: char) (s: Style) =
        if column >= maxColumns then
            newLine true

        if column < current.Count then current[column] <- struct (c, s) else current.Add(struct (c, s))
        column <- column + 1

    /// Handles one escape sequence at `i` (text[i] = ESC); returns the index after it, or -1 when
    /// the sequence is not complete yet.
    let escape (text: string) (i: int) (isError: bool) =
        let n = text.Length

        if i + 1 >= n then
            -1
        else
            match text[i + 1] with
            | '[' ->
                // CSI: parameters, then a final byte in @..~
                let mutable j = i + 2

                while j < n && not (text[j] >= '@' && text[j] <= '~') do
                    j <- j + 1

                if j >= n then
                    -1
                else
                    let body = text.Substring(i + 2, j - i - 2)

                    match text[j] with
                    | 'm' ->
                        let parameters =
                            body.Split([| ';'; ':' |], StringSplitOptions.None)
                            |> Array.map (fun p -> match Int32.TryParse p with | true, v -> v | _ -> 0)
                            |> List.ofArray

                        if isError then errorStyle <- applySgr errorStyle parameters
                        else style <- applySgr style parameters
                    | 'K' ->
                        // Erase in line: from the cursor (0), to the cursor (1), the whole line (2).
                        match body with
                        | "" | "0" -> if column < current.Count then current.RemoveRange(column, current.Count - column)
                        | "2" ->
                            current.Clear()
                            column <- 0
                        | _ -> ()
                    | 'J' ->
                        // Erase in display: the whole output of the cell (2, 3), or from the cursor (0).
                        match body with
                        | "2" | "3" ->
                            dropped <- dropped + lines.Count
                            lines.Clear()
                            continues.Clear()
                            breaks <- 0
                            current.Clear()
                            column <- 0
                            clears <- clears + 1
                        | "" | "0" -> if column < current.Count then current.RemoveRange(column, current.Count - column)
                        | _ -> ()
                    | 'H' | 'f' ->
                        // Cursor position: only the line being written can change, so only its column counts.
                        let parts = body.Split(';')
                        let n = if parts.Length > 1 then (match Int32.TryParse parts[1] with | true, v -> max 1 v | _ -> 1) else 1
                        column <- min (n - 1) current.Count
                    | 'G' ->
                        // Cursor to column n (1-based).
                        let n = match Int32.TryParse body with | true, v -> max 1 v | _ -> 1
                        column <- min (n - 1) current.Count
                    | _ -> ()

                    j + 1
            | ']' ->
                // OSC (hyperlinks, titles): up to BEL or ESC \. A sequence without an end must not
                // keep the output after it: a line break ends it too, and a very long one is text.
                let rec finish j =
                    if j >= n then (if n - i > maxOsc then i + 2 else -1)
                    else
                        match text[j] with
                        | '\a' -> j + 1
                        | '\n' | '\r' -> j
                        | '\x1b' when j + 1 < n && text[j + 1] = '\\' -> j + 2
                        | _ -> finish (j + 1)

                finish (i + 2)
            | _ -> i + 2

    /// The completed lines kept (the oldest ones go after maxLines). A wrapped line is more
    /// than one of them.
    member _.Lines: IReadOnlyList<Line> = lines

    /// The line being written.
    member _.Current: Line = segmentsOf current

    /// Completed lines removed to stay under maxLines.
    member _.Dropped = dropped

    /// True when kept row `i` continues in the next row, without a line break.
    member _.Wraps(i: int) = continues[i]

    /// The rows that ended with a line break since the last clear, also the removed ones: the
    /// number of complete lines.
    member _.Breaks = breaks

    /// How many times the output was cleared (ESC[2J): views draw it again from the start.
    member _.Clears = clears

    member _.TotalChars = totalChars

    /// Changes on every write; views compare it to know what to redraw.
    member _.Version = version

    member _.IsEmpty = lines.Count = 0 && current.Count = 0

    member _.Write(text: string, isError: bool) =
        if not (String.IsNullOrEmpty text) then
            version <- version + 1
            totalChars <- totalChars + int64 text.Length

            let text =
                if pending.Length > 0 then
                    let t = pending.ToString() + text
                    pending.Clear() |> ignore
                    t
                else
                    text

            let n = text.Length
            let mutable i = 0

            while i < n do
                match text[i] with
                | '\n' ->
                    newLine false
                    i <- i + 1
                | '\r' ->
                    if i + 1 < n && text[i + 1] = '\n' then
                        newLine false
                        i <- i + 2
                    elif i + 1 = n then
                        // Maybe the \n comes in the next write: keep it for then.
                        pending.Append '\r' |> ignore
                        i <- i + 1
                    else
                        column <- 0
                        i <- i + 1
                | '\b' ->
                    column <- max 0 (column - 1)
                    i <- i + 1
                | '\x1b' ->
                    match escape text i isError with
                    | -1 ->
                        pending.Append(text, i, n - i) |> ignore
                        i <- n
                    | next -> i <- next
                | '\a' -> i <- i + 1
                | c ->
                    put c (if isError then errorStyle else style)
                    i <- i + 1

    /// A lone \r at the very end means "back to the line start" once nothing more arrives.
    member _.Flush() =
        if pending.Length > 0 && pending.ToString() = "\r" then
            pending.Clear() |> ignore
            column <- 0

    /// The text as writes: (text with SGR sequences, from the error stream). Written to a new
    /// TerminalText in order, they give the same lines. At most the last `maxLines` lines.
    member _.Chunks(maxLines: int) : struct (string * bool)[] =
        let result = List<struct (string * bool)>()

        let add (line: Line) (ending: string) =
            if line.Length = 0 then
                if ending <> "" then result.Add(struct (ending, false))
            else
                line
                |> Array.iteri (fun i s ->
                    let text = sgr s.Style + s.Text + (if i = line.Length - 1 then ending else "")
                    result.Add(struct (text, s.Style.IsError)))

        for i in max 0 (lines.Count - maxLines) .. lines.Count - 1 do
            add lines[i] (if continues[i] then "" else "\n")

        add (segmentsOf current) ""
        result.ToArray()

    /// The kept lines, and the line being written when it has text.
    member _.LineCount = lines.Count + (if current.Count > 0 then 1 else 0)

    /// The text without styles of at most `count` kept lines from line `first` (0 is the oldest
    /// kept line), joined with new lines. A short summary does not build all of a long output.
    member this.PlainLines(first: int, count: int) =
        let sb = StringBuilder()
        let first = max 0 first

        for i in first .. min this.LineCount (first + count) - 1 do
            if i > first && not continues[i - 1] then
                sb.Append(Environment.NewLine) |> ignore

            if i < lines.Count then
                for s in lines[i] do
                    sb.Append s.Text |> ignore
            else
                for struct (c, _) in current do
                    sb.Append c |> ignore

        sb.ToString()

    /// All text without styles, for copying.
    member _.PlainText =
        let sb = StringBuilder()

        for i in 0 .. lines.Count - 1 do
            for s in lines[i] do
                sb.Append s.Text |> ignore

            if not continues[i] then
                sb.Append(Environment.NewLine) |> ignore

        for struct (c, _) in current do
            sb.Append c |> ignore

        sb.ToString()

/// The 16 basic ANSI colors, as 0xRRGGBB, for dark and light backgrounds.
let basicColors (dark: bool) =
    if dark then
        [| 0x000000; 0xCD3131; 0x0DBC79; 0xE5E510; 0x2472C8; 0xBC3FBC; 0x11A8CD; 0xE5E5E5
           0x666666; 0xF14C4C; 0x23D18B; 0xF5F543; 0x3B8EEA; 0xD670D6; 0x29B8DB; 0xFFFFFF |]
    else
        [| 0x000000; 0xCD3131; 0x00BC00; 0x949800; 0x0451A5; 0xBC05BC; 0x0598BC; 0x555555
           0x666666; 0xCD3131; 0x14CE14; 0xB5BA00; 0x0451A5; 0xBC05BC; 0x0598BC; 0xA5A5A5 |]

/// The RGB value of a palette entry (0-255).
let paletteColor (dark: bool) (index: int) =
    if index < 16 then
        (basicColors dark)[index]
    elif index < 232 then
        let i = index - 16
        let level v = if v = 0 then 0 else 55 + v * 40
        (level (i / 36) <<< 16) ||| (level ((i / 6) % 6) <<< 8) ||| level (i % 6)
    else
        let v = 8 + (index - 232) * 10
        (v <<< 16) ||| (v <<< 8) ||| v
