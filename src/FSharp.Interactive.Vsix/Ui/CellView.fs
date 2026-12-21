/// One cell of the transcript, as a FlowDocument section: header, code, console output, input
/// request, then diagnostics, exception and the declared values.
module FSharp.Interactive.Ui.CellView

open System
open System.Collections.Generic
open System.IO
open System.Text
open System.Threading.Tasks
open System.Windows
open System.Windows.Controls
open System.Windows.Documents
open System.Windows.Input
open System.Windows.Media

open Microsoft.VisualStudio.Imaging
open Microsoft.VisualStudio.Imaging.Interop

open FSharp.Interactive
open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic

type Services =
    {
        /// Run the cell again: in place in notebook mode, else as a new cell.
        Rerun: Cell -> unit
        /// Notebook mode is on.
        Notebook: unit -> bool
        /// Run the cells from the first to this one, in place; true: in a new session first.
        RunToHere: Cell -> bool -> unit
        /// Edit the cell's code in the input box (notebook mode: the edit runs in its place).
        EditCell: Cell -> unit
        Delete: Cell -> unit
        /// Move the cell up (-1) or down (1).
        Move: Cell -> int -> unit
        /// Puts code into the input box.
        Edit: string -> unit
        /// Opens a file at a 1-based line and 0-based column.
        Navigate: string -> int -> int -> unit
        /// The box for the program's input takes the keyboard focus when it shows.
        InputFocus: unit -> bool
        ProvideInput: Cell -> string -> unit
        Interrupt: unit -> unit
        Reset: unit -> unit
        Values: ValueTree.Services
        Table: int -> Task<TableResult>
        Chart: int -> Task<ChartResult>
        Image: int -> Task<ImageResult>
        OpenText: string -> string -> unit
        /// The control that owns the styles (Controls.createResources).
        StyleOwner: FrameworkElement
    }

let private codeLinesShown = 10
let private codeLinesBeforeCollapse = 16

let private isMissing (value: obj) = isNull value

let private severityMoniker (severity: string) =
    match severity with
    | Severity.Error -> KnownMonikers.StatusError
    | Severity.Warning -> KnownMonikers.StatusWarning
    | _ -> KnownMonikers.StatusInformation

let private severityBrush (severity: string) : Brush =
    match severity with
    | Severity.Error -> Palette.Error
    | Severity.Warning -> Palette.Warning
    | _ -> Palette.Dim

let private icon moniker = InlineUIContainer(Controls.crisp moniker 14.0, BaselineAlignment = BaselineAlignment.Center)

let private shortTypeName (name: string) =
    match name with
    | null -> ""
    | n -> n.Substring(n.LastIndexOf('.') + 1)

let private lineCount (text: string) =
    let mutable n = 1

    for c in text do
        if c = '\n' then n <- n + 1

    n

let private firstLines (text: string) (count: int) =
    let lines = text.Replace("\r\n", "\n").Split('\n')
    String.Join("\n", lines |> Array.truncate count)

type CellView(cell: Cell, services: Services) =
    let section = Section(Margin = Thickness(0.0, 0.0, 0.0, 14.0), Padding = Thickness(10.0, 0.0, 0.0, 0.0), BorderThickness = Thickness(3.0, 0.0, 0.0, 0.0))
    let outputSection = Section()
    let inputSection = Section()
    let resultSection = Section()

    // Header
    let headerGrid = Grid(Margin = Thickness(0.0, 0.0, 0.0, 2.0))
    let statusText = TextBlock(Foreground = Palette.Dim, FontSize = 11.0, VerticalAlignment = VerticalAlignment.Center, Margin = Thickness(4.0, 0.0, 0.0, 0.0))
    let statusIcon = ContentControl(Width = 14.0, Height = 14.0, Focusable = false, VerticalAlignment = VerticalAlignment.Center)
    let progress = ProgressBar(IsIndeterminate = true, Width = 48.0, Height = 3.0, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Foreground = Palette.Accent, Background = Brushes.Transparent, BorderThickness = Thickness 0.0)
    // Invisible (not Hidden) until the pointer or the keyboard focus is in the cell: a hidden button
    // cannot take the focus, so Tab could not get to it.
    let actions = StackPanel(Orientation = Orientation.Horizontal, Opacity = 0.0, Margin = Thickness(8.0, 0.0, 0.0, 0.0))
    let interruptLink = Button(Content = "Stop", Visibility = Visibility.Collapsed, Margin = Thickness(8.0, 0.0, 0.0, 0.0), VerticalAlignment = VerticalAlignment.Center, FontSize = 11.0)
    let resetLink = Button(Content = "Reset session", Visibility = Visibility.Collapsed, Margin = Thickness(8.0, 0.0, 0.0, 0.0), VerticalAlignment = VerticalAlignment.Center, FontSize = 11.0)

    // Output
    let mutable outputParagraph: Paragraph = null
    let outputTail = List<Inline>()
    let mutable renderedLines = 0
    // The runs of the completed lines on view, oldest first, the line breaks and the characters in them.
    let shownRuns = Queue<Run>()
    let mutable separators = 0
    let mutable shownChars = 0
    // The first line on view lost its start: it was longer than the view shows.
    let mutable partial = false
    let mutable renderedAny = false
    let mutable truncated: Paragraph = null
    let mutable truncatedCount: Run = null
    let mutable outputPending = false
    let mutable renderedVersion = -1
    let mutable renderedClears = 0
    let mutable inputBox: TextBox = null
    let mutable shownState = Queued
    let mutable stale = false
    let mutable editing = false
    let mutable originLink: Button = null
    // The code paragraph: all its lines show, it has the compiler's colors, and how to draw it again.
    let mutable codeExpanded = false
    let mutable codeColored = false
    let mutable drawCode = ignore

    let staleBadge =
        Border(
            Child = TextBlock(Text = "stale", FontSize = 10.0, Foreground = Palette.Warning),
            BorderBrush = Palette.Warning,
            BorderThickness = Thickness 1.0,
            CornerRadius = CornerRadius 3.0,
            Padding = Thickness(4.0, 0.0, 4.0, 0.0),
            Margin = Thickness(8.0, 0.0, 0.0, 0.0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            ToolTip = "A cell above this one ran after it, so its values can be out of date. Run this cell again, or Run to here."
        )

    let editingBadge =
        Border(
            Child = TextBlock(Text = "editing", FontSize = 10.0, Foreground = Palette.Accent),
            BorderBrush = Palette.Accent,
            BorderThickness = Thickness 1.0,
            CornerRadius = CornerRadius 3.0,
            Padding = Thickness(4.0, 0.0, 4.0, 0.0),
            Margin = Thickness(8.0, 0.0, 0.0, 0.0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            ToolTip = "This cell's code is in the input box. Run it there to update the cell; Esc cancels."
        )

    let actionButton moniker (tip: string) (onClick: unit -> unit) =
        let b = Button(Content = Controls.crisp moniker 14.0, ToolTip = tip, Style = Controls.style services.StyleOwner "CellAction")
        // An image button: screen readers need its name.
        System.Windows.Automation.AutomationProperties.SetName(b, tip)
        b.Click.Add(fun _ -> onClick ())
        b

    let buildHeader () =
        headerGrid.ColumnDefinitions.Add(ColumnDefinition(Width = GridLength.Auto))
        headerGrid.ColumnDefinitions.Add(ColumnDefinition(Width = GridLength(1.0, GridUnitType.Star)))
        headerGrid.ColumnDefinitions.Add(ColumnDefinition(Width = GridLength.Auto))

        let left = StackPanel(Orientation = Orientation.Horizontal)

        let number =
            TextBlock(
                Text = (if String.IsNullOrEmpty cell.Code then "output" else $"[{cell.Number}]"),
                Foreground = Palette.Dim,
                FontFamily = Palette.CodeFont,
                FontSize = 11.0,
                VerticalAlignment = VerticalAlignment.Center
            )

        left.Children.Add number |> ignore

        match cell.Origin with
        | null -> ()
        | origin ->
            let link =
                Button(
                    Content = Echo.origin origin.Path origin.FirstLine origin.LastLine,
                    ToolTip = $"{origin.Path}{Environment.NewLine}Go to the code",
                    Style = Controls.style services.StyleOwner "Link",
                    FontSize = 11.0,
                    Margin = Thickness(8.0, 0.0, 0.0, 0.0),
                    VerticalAlignment = VerticalAlignment.Center
                )

            // The lines of now: the Origin follows the edits of the file.
            link.Click.Add(fun _ -> services.Navigate origin.Path origin.FirstLine 0)
            originLink <- link
            left.Children.Add link |> ignore

        if cell.Debug then
            left.Children.Add(Controls.text "  • debug" Palette.Warning) |> ignore

        left.Children.Add staleBadge |> ignore
        left.Children.Add editingBadge |> ignore

        Grid.SetColumn(left, 0)
        headerGrid.Children.Add left |> ignore

        let right = StackPanel(Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right)
        interruptLink.Style <- Controls.style services.StyleOwner "Link"
        resetLink.Style <- Controls.style services.StyleOwner "Link"
        interruptLink.Click.Add(fun _ -> services.Interrupt())
        resetLink.Click.Add(fun _ -> services.Reset())

        if not (String.IsNullOrEmpty cell.Code) then
            let run = actionButton KnownMonikers.Refresh "Run again" (fun () -> services.Rerun cell)

            // The tip says what Run again does in the mode of now.
            run.ToolTipOpening.Add(fun _ ->
                run.ToolTip <- if services.Notebook() then "Run again, in place" else "Run again, as a new cell")

            actions.Children.Add run |> ignore
            actions.Children.Add(actionButton KnownMonikers.Edit "Edit in the input box" (fun () -> services.EditCell cell)) |> ignore
            actions.Children.Add(actionButton KnownMonikers.Copy "Copy the code" (fun () -> Controls.copyToClipboard cell.Code)) |> ignore

        // More: the notebook commands, and Delete.
        let more = Button(Content = TextBlock(Text = "⋯", FontSize = 13.0, Margin = Thickness(2.0, -3.0, 2.0, 0.0)), ToolTip = "More", Style = Controls.style services.StyleOwner "CellAction")
        System.Windows.Automation.AutomationProperties.SetName(more, "More cell commands")

        let cellMenuItems () =
            let finished = cell.State.IsFinished
            let canRun = finished && not (String.IsNullOrEmpty cell.Code)
            // Run to here and Move: in notebook mode only.
            let notebook = services.Notebook()

            [ VsMenu.item VsMenu.Ids.RunToHere (fun () -> services.RunToHere cell false) |> VsMenu.enabled canRun |> VsMenu.visible notebook
              VsMenu.item VsMenu.Ids.RestartAndRunToHere (fun () -> services.RunToHere cell true) |> VsMenu.enabled canRun |> VsMenu.visible notebook
              VsMenu.item VsMenu.Ids.MoveCellUp (fun () -> services.Move cell -1) |> VsMenu.visible notebook
              VsMenu.item VsMenu.Ids.MoveCellDown (fun () -> services.Move cell 1) |> VsMenu.visible notebook
              VsMenu.item VsMenu.Ids.DeleteCell (fun () -> services.Delete cell) |> VsMenu.enabled finished ]

        more.Click.Add(fun _ -> VsMenu.showBelow VsMenu.Ids.CellMenu more (cellMenuItems ()))
        actions.Children.Add more |> ignore

        // Shift+F10 or the Menu key on a button of the cell: the cell menu, below ⋯.
        VsMenu.attachAt VsMenu.Ids.CellMenu actions (fun () -> Some(more.TranslatePoint(Point(0.0, more.ActualHeight), actions))) cellMenuItems

        right.Children.Add progress |> ignore
        right.Children.Add statusIcon |> ignore
        right.Children.Add statusText |> ignore
        right.Children.Add interruptLink |> ignore
        right.Children.Add resetLink |> ignore
        right.Children.Add actions |> ignore
        Grid.SetColumn(right, 2)
        headerGrid.Children.Add right |> ignore
        section.Blocks.Add(BlockUIContainer(headerGrid))

    let codeParagraph () =
        let p =
            Paragraph(
                Background = Palette.CodeBackground,
                Padding = Thickness(8.0, 4.0, 8.0, 4.0),
                Margin = Thickness(0.0)
            )

        let total = lineCount cell.Code

        let rec draw () =
            let colors =
                match cell.Result with
                | Some r -> r.colors
                | None -> null

            codeColored <- not (isNull colors)
            Palette.codeFont p
            p.Inlines.Clear()

            if codeExpanded || total <= codeLinesBeforeCollapse then
                p.Inlines.AddRange(Controls.coloredCodeInlines (cell.Code.Replace("\r\n", "\n")) colors)
            else
                p.Inlines.AddRange(Controls.coloredCodeInlines (firstLines cell.Code codeLinesShown) colors)
                p.Inlines.Add(LineBreak())
                let more = Button(Content = $"… {total - codeLinesShown} more lines", Style = Controls.style services.StyleOwner "Link", FontSize = 11.0)

                more.Click.Add(fun _ ->
                    codeExpanded <- true
                    draw ())

                p.Inlines.Add(InlineUIContainer(more, BaselineAlignment = BaselineAlignment.Center))

        draw ()
        drawCode <- draw
        p

    let runOf (segment: Terminal.Segment) (text: string) =
        let run = Run(text)
        let s = segment.Style

        match Palette.terminalBrush s.Foreground with
        | null -> if s.IsError then run.Foreground <- Palette.Error
        | b -> run.Foreground <- b

        match Palette.terminalBrush s.Background with
        | null -> ()
        | b -> run.Background <- b

        if s.Bold then run.FontWeight <- FontWeights.Bold
        if s.Italic then run.FontStyle <- FontStyles.Italic
        if s.Underline then run.TextDecorations <- TextDecorations.Underline
        run

    /// The notice above a long output: the window shows only its last lines.
    let showTruncated (shown: int) (hidden: int) =
        // Output can continue for a long time after the limit: make the notice once, and then
        // change only its count.
        if isNull truncated then
            truncated <- Paragraph(Margin = Thickness(0.0, 4.0, 0.0, 0.0), Foreground = Palette.Warning, FontSize = 11.0)
            truncatedCount <- Run()
            truncated.Inlines.Add truncatedCount
            let openAll = Button(Content = "Open the output in an editor", Style = Controls.style services.StyleOwner "Link", FontSize = 11.0)
            openAll.Click.Add(fun _ -> services.OpenText $"Output-{cell.Number}.txt" cell.Output.PlainText)
            truncated.Inlines.Add(InlineUIContainer(openAll, BaselineAlignment = BaselineAlignment.Center))
            outputSection.Blocks.InsertBefore(outputParagraph, truncated)

        truncatedCount.Text <-
            if hidden > 0 then
                $"The output is long: the window shows its last {shown} lines ({hidden} lines before them). "
            else
                "The output is long: the window shows only the end of its first line. "

    // Copy and Open, at the top right of the console output while the pointer is on it.
    let outputActions =
        lazy
            let panel = StackPanel(Orientation = Orientation.Horizontal, Background = Palette.CodeBackground)
            panel.Children.Add(actionButton KnownMonikers.Copy "Copy the output" (fun () -> Controls.copyToClipboard cell.Output.PlainText)) |> ignore
            panel.Children.Add(actionButton KnownMonikers.OpenFile "Open the output in an editor" (fun () -> services.OpenText $"Output-{cell.Number}.txt" cell.Output.PlainText)) |> ignore
            panel

    /// The window shows the last lines of a long output (Settings.MaxOutputLines), as a terminal
    /// does: the newest output is the part that a long run shows its progress in.
    let renderOutput () =
        let output = cell.Output
        let limit = Settings.current.MaxOutputLines
        // Also at most this many characters: a long line makes a paragraph that takes too long
        // to lay out at each update.
        let budget = limit * 80

        let restart () =
            renderedAny <- false
            separators <- 0
            shownChars <- 0
            partial <- false
            shownRuns.Clear()
            outputTail.Clear()

            if not (isNull outputParagraph) then
                outputParagraph.Inlines.Clear()

        if output.Clears <> renderedClears then
            renderedClears <- output.Clears
            renderedLines <- output.Dropped
            restart ()

            if not (isNull truncated) then
                outputSection.Blocks.Remove truncated |> ignore
                truncated <- null

        if not output.IsEmpty && output.Version <> renderedVersion then
            renderedVersion <- output.Version

            if isNull outputParagraph then
                outputParagraph <- Paragraph(Margin = Thickness(0.0, 4.0, 0.0, 0.0), Padding = Thickness(8.0, 0.0, 0.0, 0.0))
                Palette.codeFont outputParagraph

                outputSection.Blocks.Add outputParagraph
                Controls.hoverActions outputParagraph (outputActions.Force())

            for i in outputTail do
                outputParagraph.Inlines.Remove i |> ignore

            outputTail.Clear()

            let lines = output.Lines
            let firstKept = output.Dropped
            let total = firstKept + lines.Count
            let mutable i = max renderedLines firstKept

            // The new lines that the view can show, from the newest back.
            let mutable start = total
            let mutable chars = 0

            while start > i && total - start < limit && chars < budget do
                start <- start - 1

                for segment in lines[start - firstKept] do
                    chars <- chars + segment.Text.Length

            // More new lines than the window shows: the lines on view now all go, and only the
            // last ones are made.
            if start > i then
                restart ()
                i <- start
                partial <- start > firstKept && output.Wraps(start - 1 - firstKept)

            // A row starts with the line break before it: so the first line of the view can go
            // with the text before its first break. The rows of a wrapped line join without one.
            let breakBefore (row: int) =
                renderedAny && (row - 1 < firstKept || not (output.Wraps(row - 1 - firstKept)))

            let batch = StringBuilder()
            let mutable batchSegment = Unchecked.defaultof<Terminal.Segment>
            let mutable hasBatch = false

            let flush () =
                if batch.Length > 0 then
                    let text = batch.ToString()
                    let run = runOf batchSegment text
                    outputParagraph.Inlines.Add run
                    shownRuns.Enqueue run
                    separators <- separators + (text |> Seq.filter (fun c -> c = '\n') |> Seq.length)
                    shownChars <- shownChars + text.Length
                    batch.Clear() |> ignore

            let append (segment: Terminal.Segment) (text: string) =
                if not hasBatch || segment.Style <> batchSegment.Style then
                    flush ()
                    batchSegment <- segment
                    hasBatch <- true

                batch.Append text |> ignore

            while i < total do
                let line = lines[i - firstKept]

                if breakBefore i then
                    append (if line.Length > 0 then line[0] else { Terminal.Text = ""; Terminal.Style = Terminal.plain }) "\n"

                for segment in line do
                    append segment segment.Text

                renderedAny <- true
                i <- i + 1

            flush ()
            renderedLines <- i

            // Over the limits: the first lines go, and the last line stays. A run can hold many
            // lines: it loses the text up to a line break, with one change of its text.
            let over () = separators + 1 > limit || shownChars > budget

            while renderedAny && separators > 0 && shownRuns.Count > 0 && over () do
                let run = shownRuns.Peek()
                let text = run.Text
                let mutable cut = -1
                let mutable next = text.IndexOf '\n'

                if next < 0 then
                    // All of it is in the first line, which goes.
                    cut <- text.Length - 1
                else
                    while next >= 0 && separators > 0 && (separators + 1 > limit || shownChars - (cut + 1) > budget) do
                        cut <- next
                        separators <- separators - 1
                        next <- text.IndexOf('\n', cut + 1)

                shownChars <- shownChars - (cut + 1)

                // A cut at a line break: the first line on view now is complete.
                if cut >= 0 && text[cut] = '\n' then
                    partial <- false

                if cut + 1 >= text.Length then
                    outputParagraph.Inlines.Remove run |> ignore
                    shownRuns.Dequeue() |> ignore
                elif cut >= 0 then
                    run.Text <- text.Substring(cut + 1)

            // One line is left, and it is still too long: its start goes. The cut goes a quarter
            // below the limit, so that the text on view does not move at each update.
            if shownChars > budget then
                let mutable remove = shownChars - budget * 3 / 4
                partial <- true

                while remove > 0 && shownRuns.Count > 0 do
                    let run = shownRuns.Peek()
                    let text = run.Text

                    if text.Length <= remove then
                        outputParagraph.Inlines.Remove run |> ignore
                        shownRuns.Dequeue() |> ignore
                        shownChars <- shownChars - text.Length
                        remove <- remove - text.Length
                    else
                        // Do not separate the two halves of a surrogate pair.
                        let n = if Char.IsLowSurrogate text[remove] then remove + 1 else remove
                        run.Text <- text.Substring n
                        shownChars <- shownChars - n
                        remove <- 0

            let current = output.Current

            if current.Length > 0 then
                if breakBefore total then
                    let separator = Run("\n")
                    outputParagraph.Inlines.Add separator
                    outputTail.Add separator

                for segment in current do
                    let run = runOf segment segment.Text
                    outputParagraph.Inlines.Add run
                    outputTail.Add run

            // The complete lines before the first line on view: all of them, without the ones
            // whose breaks are on view.
            let shown = if renderedAny then separators + 1 else 0
            let lastBreak = if lines.Count > 0 && not (output.Wraps(lines.Count - 1)) then 1 else 0
            let hidden = output.Breaks - separators - lastBreak

            if hidden > 0 || partial then
                showTruncated shown hidden

    /// Enter sends the line in the box for the program's input, Esc sends end of input. True
    /// when the key did something.
    let inputKey (key: Key) =
        match key with
        | _ when isNull inputBox -> false
        | Key.Enter ->
            services.ProvideInput cell inputBox.Text
            true
        | Key.Escape ->
            services.ProvideInput cell null
            true
        | _ -> false

    let renderInput () =
        match cell.Input with
        | null ->
            if not (isNull inputBox) then
                inputSection.Blocks.Clear()
                inputBox <- null
        | _ when not (isNull inputBox) -> ()
        | _ ->
            let panel = DockPanel(Margin = Thickness(8.0, 4.0, 0.0, 2.0))
            let label = Controls.text "The program reads input:" Palette.Accent
            label.Margin <- Thickness(0.0, 0.0, 8.0, 0.0)
            DockPanel.SetDock(label, Dock.Left)
            let box = TextBox(Style = Controls.style services.StyleOwner "InputBox", FontFamily = Palette.CodeFont, FontSize = Palette.CodeSize, MinWidth = 200.0)
            box.ToolTip <- "Enter sends the line. Esc sends end of input."

            box.PreviewKeyDown.Add(fun e -> if inputKey e.Key then e.Handled <- true)

            panel.Children.Add label |> ignore
            panel.Children.Add box |> ignore
            inputSection.Blocks.Add(BlockUIContainer(panel))
            inputBox <- box
            if services.InputFocus() then
                box.Loaded.Add(fun _ -> box.Focus() |> ignore)

    let table (handle: int) =
        let host = StackPanel(Margin = Thickness(8.0, 4.0, 0.0, 4.0))
        host.Children.Add(Controls.text "…" Palette.Dim) |> ignore

        services.Table(handle).ContinueWith(
            (fun (t: Task<TableResult>) ->
                host.Children.Clear()

                if t.IsFaulted || t.IsCanceled || isMissing (box t.Result) then
                    host.Children.Add(Controls.text (ValueTree.failure t "Cannot show a table for this value.") Palette.Error) |> ignore
                else
                    let result = t.Result

                    let grid =
                        DataGrid(
                            AutoGenerateColumns = false,
                            IsReadOnly = true,
                            HeadersVisibility = DataGridHeadersVisibility.Column,
                            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                            HorizontalGridLinesBrush = Palette.CellBorder,
                            Background = Palette.Background,
                            RowBackground = Palette.Background,
                            AlternatingRowBackground = Palette.HeaderBackground,
                            Foreground = Palette.Foreground,
                            BorderBrush = Palette.CellBorder,
                            BorderThickness = Thickness 1.0,
                            MaxHeight = 360.0,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            FontFamily = Palette.CodeFont,
                            FontSize = Palette.CodeSize,
                            ColumnHeaderStyle = Controls.style services.StyleOwner "TableHeader",
                            CellStyle = Controls.style services.StyleOwner "TableCell",
                            SelectionUnit = DataGridSelectionUnit.CellOrRowHeader,
                            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader
                        )

                    result.columns
                    |> Array.iteri (fun i name ->
                        grid.Columns.Add(DataGridTextColumn(Header = name, Binding = Data.Binding($"[{i}]"), MaxWidth = 480.0)))

                    grid.ItemsSource <- result.rows
                    host.Children.Add grid |> ignore

                    if result.total > result.rows.Length then
                        host.Children.Add(Controls.text $"The first {result.rows.Length} of {result.total} rows." Palette.Dim) |> ignore),
            TaskScheduler.FromCurrentSynchronizationContext()
        )
        |> ignore

        host

    let chart (handle: int) =
        let host = StackPanel(Margin = Thickness(8.0, 4.0, 0.0, 4.0))
        host.Children.Add(Controls.text "…" Palette.Dim) |> ignore

        services.Chart(handle).ContinueWith(
            (fun (t: Task<ChartResult>) ->
                host.Children.Clear()

                if t.IsFaulted || t.IsCanceled || isMissing (box t.Result) then
                    host.Children.Add(Controls.text (ValueTree.failure t "Cannot draw a chart for this value.") Palette.Error) |> ignore
                else
                    host.Children.Add(Chart.create t.Result) |> ignore),
            TaskScheduler.FromCurrentSynchronizationContext()
        )
        |> ignore

        host

    /// A chip after a `val` line that opens a block below the item's paragraph; `startOpen`
    /// opens it at once.
    let toggleChipWith (startOpen: bool) (label: string) (openLabel: string) (after: Paragraph) (create: unit -> FrameworkElement) =
        let chip = Button(Content = label, Style = Controls.style services.StyleOwner "Chip")
        let mutable shown: BlockUIContainer = null

        let toggle () =
            if isNull shown then
                shown <- BlockUIContainer(create (), Margin = Thickness(8.0, 2.0, 0.0, 4.0))
                resultSection.Blocks.InsertAfter(after, shown)
                chip.Content <- openLabel
            else
                resultSection.Blocks.Remove shown |> ignore
                shown <- null
                chip.Content <- label

        chip.Click.Add(fun _ -> toggle ())

        if startOpen then
            toggle ()

        InlineUIContainer(chip, BaselineAlignment = BaselineAlignment.Center)

    let toggleChip label openLabel after create = toggleChipWith false label openLabel after create

    /// A picture value, at its size or smaller. Right-click: copy it, or save it as a file.
    let picture (handle: int) =
        let host = StackPanel(Margin = Thickness(8.0, 4.0, 0.0, 4.0), HorizontalAlignment = HorizontalAlignment.Left)
        host.Children.Add(Controls.text "…" Palette.Dim) |> ignore

        services.Image(handle).ContinueWith(
            (fun (t: Task<ImageResult>) ->
                host.Children.Clear()

                if t.IsFaulted || t.IsCanceled || isMissing (box t.Result) || isNull t.Result.data then
                    host.Children.Add(Controls.text (ValueTree.failure t "Cannot show this picture.") Palette.Error) |> ignore
                else
                    try
                        let data = t.Result.data
                        let bitmap = Imaging.BitmapImage()
                        bitmap.BeginInit()
                        bitmap.CacheOption <- Imaging.BitmapCacheOption.OnLoad
                        bitmap.StreamSource <- new MemoryStream(data)
                        bitmap.EndInit()
                        bitmap.Freeze()

                        // Pixels as they are (not the file's DPI); smaller when the window is narrow.
                        let image =
                            Image(
                                Source = bitmap,
                                Stretch = Stretch.Uniform,
                                MaxWidth = float bitmap.PixelWidth,
                                MaxHeight = min (float bitmap.PixelHeight) 480.0,
                                HorizontalAlignment = HorizontalAlignment.Left,
                                ToolTip = $"{bitmap.PixelWidth} × {bitmap.PixelHeight} pixels. Right-click to copy or save it."
                            )

                        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality)
                        // For screen readers and UI tests.
                        System.Windows.Automation.AutomationProperties.SetName(image, "Picture")
                        System.Windows.Automation.AutomationProperties.SetHelpText(image, $"{bitmap.PixelWidth} × {bitmap.PixelHeight} pixels")

                        let savePicture () =
                            let extension =
                                if data.Length > 2 && data[0] = 0xFFuy && data[1] = 0xD8uy then ".jpg"
                                elif data.Length > 3 && data[0] = byte 'G' && data[1] = byte 'I' && data[2] = byte 'F' then ".gif"
                                elif data.Length > 1 && data[0] = byte 'B' && data[1] = byte 'M' then ".bmp"
                                else ".png"

                            let dialog = Microsoft.Win32.SaveFileDialog(FileName = "Picture" + extension, DefaultExt = extension, Filter = $"Picture (*{extension})|*{extension}")

                            if dialog.ShowDialog() = Nullable true then
                                try File.WriteAllBytes(dialog.FileName, data) with e -> Log.exn "save picture" e

                        VsMenu.attach VsMenu.Ids.PictureMenu image (fun () ->
                            [ VsMenu.item VsMenu.Ids.CopyPicture (fun () -> try Clipboard.SetImage bitmap with e -> Log.exn "copy picture" e)
                              VsMenu.item VsMenu.Ids.SavePictureAs savePicture ])
                        host.Children.Add image |> ignore
                    with e ->
                        Log.exn "picture" e
                        host.Children.Add(Controls.text "Cannot show this picture." Palette.Error) |> ignore),
            TaskScheduler.FromCurrentSynchronizationContext()
        )
        |> ignore

        host

    let renderDiagnostic (d: Diagnostic) =
        let p = Paragraph(Margin = Thickness(0.0, 3.0, 0.0, 0.0), Padding = Thickness(8.0, 0.0, 0.0, 0.0))
        p.Inlines.Add(icon (severityMoniker d.severity))
        p.Inlines.Add(Run(" "))

        if d.code > 0 then
            p.Inlines.Add(Run($"FS{d.code:D4}", Foreground = severityBrush d.severity, FontWeight = FontWeights.SemiBold))
            p.Inlines.Add(Run(" "))

        p.Inlines.Add(Run(d.message))
        let isFile = not (String.IsNullOrEmpty d.fileName) && Path.IsPathRooted d.fileName && File.Exists d.fileName

        if isFile then
            let link = Hyperlink(Run($"{Path.GetFileName d.fileName}({d.startLine},{d.startColumn + 1})"), Foreground = Palette.Accent)
            link.ToolTip <- d.fileName
            link.Click.Add(fun _ -> services.Navigate d.fileName d.startLine d.startColumn)
            p.Inlines.Add(Run("  "))
            p.Inlines.Add link
        elif d.startLine > 0 then
            p.Inlines.Add(Run($"  ({d.startLine},{d.startColumn + 1})", Foreground = Palette.Dim))

        resultSection.Blocks.Add p

    let renderError (e: ErrorInfo) =
        let p = Paragraph(Margin = Thickness(0.0, 3.0, 0.0, 0.0), Padding = Thickness(8.0, 0.0, 0.0, 0.0))
        p.Inlines.Add(icon KnownMonikers.StatusError)
        p.Inlines.Add(Run(" " + shortTypeName e.typeName, Foreground = Palette.Error, FontWeight = FontWeights.SemiBold, ToolTip = e.typeName))
        p.Inlines.Add(Run(": " + e.message))
        resultSection.Blocks.Add p

        // Where in your files it happened: the frames of the stack trace whose files exist.
        let frames =
            Echo.stackFrames e.text
            |> List.filter (fun f -> try File.Exists f.Path with _ -> false)
            |> List.truncate 6

        if not frames.IsEmpty then
            let where = Paragraph(Margin = Thickness(26.0, 1.0, 0.0, 0.0), FontSize = 11.0)

            frames
            |> List.iteri (fun i f ->
                if i > 0 then where.Inlines.Add(LineBreak())
                where.Inlines.Add(Run((if i = 0 then "at " else "called from "), Foreground = Palette.Dim))
                let link = Hyperlink(Run($"{Path.GetFileName f.Path}:{f.Line}"), Foreground = Palette.Accent, ToolTip = $"{f.Path}, line {f.Line}")
                link.Click.Add(fun _ -> services.Navigate f.Path f.Line 0)
                where.Inlines.Add link
                where.Inlines.Add(Run($"  {f.Method}", Foreground = Palette.Dim)))

            resultSection.Blocks.Add where

        if not (String.IsNullOrWhiteSpace e.text) && e.text.Trim() <> e.message.Trim() then
            let details =
                TextBox(
                    Text = e.text,
                    IsReadOnly = true,
                    BorderThickness = Thickness 0.0,
                    Background = Brushes.Transparent,
                    Foreground = Palette.Dim,
                    FontFamily = Palette.CodeFont,
                    FontSize = Palette.CodeSize - 1.0,
                    TextWrapping = TextWrapping.NoWrap,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = 300.0,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                )

            // A link that shows and hides the details: the stock Expander does not follow the theme.
            details.Visibility <- Visibility.Collapsed
            details.Margin <- Thickness(0.0, 2.0, 0.0, 0.0)
            let toggle = Button(Content = "▸ Details and stack trace", Style = Controls.style services.StyleOwner "Link", FontSize = 11.0, HorizontalAlignment = HorizontalAlignment.Left)

            toggle.Click.Add(fun _ ->
                let show = details.Visibility <> Visibility.Visible
                details.Visibility <- (if show then Visibility.Visible else Visibility.Collapsed)
                toggle.Content <- (if show then "▾ Details and stack trace" else "▸ Details and stack trace"))

            let panel = StackPanel()
            panel.Children.Add toggle |> ignore
            panel.Children.Add details |> ignore
            resultSection.Blocks.Add(BlockUIContainer(panel, Margin = Thickness(26.0, 0.0, 0.0, 2.0)))

    let renderEcho (r: ExecuteResult) =
        let values = if isNull r.values then [||] else r.values

        for item in Echo.split r.echo do
            let p = Paragraph(Margin = Thickness(0.0, 3.0, 0.0, 0.0), Padding = Thickness(8.0, 0.0, 0.0, 0.0))
            Palette.codeFont p

            match Echo.kind item.Text with
            | Echo.Code -> p.Inlines.AddRange(Controls.codeInlines item.Text)
            | Echo.Note -> p.Inlines.Add(Run(item.Text, Foreground = Palette.Dim))
            | Echo.Prose -> p.Inlines.Add(Run(item.Text))
            resultSection.Blocks.Add p

            match values |> Array.tryFind (fun v -> v.name = item.ValueName) with
            | Some v when v.handle > 0 ->
                // A restored cell has no live values: it shows only what was opened before.
                let kept (has: int -> bool) = not cell.Restored || has v.handle
                let label = if v.count >= 0 then $"▸ {v.count} items" else "▸ expand"

                if kept cell.Children.ContainsKey then
                    p.Inlines.Add(toggleChip label "▾ hide" p (fun () -> ValueTree.createExpanded services.Values v.handle :> FrameworkElement))

                if v.tabular && kept cell.Tables.ContainsKey then
                    // A byte array's table is a hex dump.
                    let name = if v.typeName = "byte array" || v.typeName = "byte[]" then "hex" else "table"
                    p.Inlines.Add(toggleChip $"⊞ {name}" $"⊟ {name}" p (fun () -> table v.handle :> FrameworkElement))

                // A picture opens at once: it is what the value is for.
                if v.image && kept cell.Images.ContainsKey then
                    p.Inlines.Add(toggleChipWith true "▸ picture" "▾ picture" p (fun () -> picture v.handle :> FrameworkElement))

                if v.chartable && kept cell.Charts.ContainsKey then
                    p.Inlines.Add(toggleChip "↗ chart" "↘ chart" p (fun () -> chart v.handle :> FrameworkElement))
            | _ -> ()

    let renderResult () =
        resultSection.Blocks.Clear()

        match cell.Result with
        | None -> ()
        | Some r ->
            // The compiler's colors of the code come with the result.
            if not codeColored && not (isNull r.colors) then
                drawCode ()

            let diagnostics = if isNull r.diagnostics then [||] else r.diagnostics

            for d in diagnostics |> Array.sortBy (fun d -> if d.severity = Severity.Error then 0 else 1) do
                renderDiagnostic d

            // One line of help for an error with a known cause.
            match diagnostics |> Array.tryPick (fun d -> Hints.forMessage d.message) with
            | Some hint ->
                let p = Paragraph(Margin = Thickness(0.0, 3.0, 0.0, 0.0), Padding = Thickness(8.0, 0.0, 0.0, 0.0), Foreground = Palette.Dim)
                p.Inlines.Add(icon KnownMonikers.StatusInformation)
                p.Inlines.Add(Run(" " + hint))
                resultSection.Blocks.Add p
            | None -> ()

            if not (isMissing (box r.error)) then
                renderError r.error

            renderEcho r

            if r.cancelled then
                let p = Paragraph(Margin = Thickness(0.0, 3.0, 0.0, 0.0), Padding = Thickness(8.0, 0.0, 0.0, 0.0), Foreground = Palette.Warning)
                p.Inlines.Add(icon KnownMonikers.StatusWarning)
                p.Inlines.Add(Run(" Stopped."))
                resultSection.Blocks.Add p

    let updateStatus () =
        let borderBrush: Brush =
            match cell.State with
            | Running -> Palette.Accent
            | Failed -> Palette.Error
            | Cancelled -> Palette.Warning
            | Queued
            | Succeeded -> Palette.CellBorder

        section.BorderBrush <- (if editing then Palette.Accent :> Brush else borderBrush)
        progress.Visibility <- (if cell.State = Running then Visibility.Visible else Visibility.Collapsed)
        interruptLink.Visibility <- (if cell.State = Running && not cell.InterruptRequested then Visibility.Visible else Visibility.Collapsed)
        resetLink.Visibility <- (if cell.State = Running && cell.InterruptRequested then Visibility.Visible else Visibility.Collapsed)

        statusIcon.Content <-
            match cell.State with
            | Succeeded when not (String.IsNullOrEmpty cell.Code) -> Controls.crisp KnownMonikers.StatusOK 14.0 :> obj
            | Failed -> Controls.crisp KnownMonikers.StatusError 14.0 :> obj
            | Cancelled -> Controls.crisp KnownMonikers.StatusWarning 14.0 :> obj
            | _ -> null

        statusText.Text <-
            match cell.State with
            | Queued -> "queued"
            | Running when cell.InterruptRequested -> "stopping…"
            | Running when not (isNull cell.Input) -> "waiting for input"
            | Running -> Echo.elapsed cell.ElapsedMilliseconds
            | _ when String.IsNullOrEmpty cell.Code -> ""
            | _ when Settings.current.ShowTimings -> Echo.elapsed cell.ElapsedMilliseconds
            | _ -> ""

        resetLink.ToolTip <- "The code does not stop. Reset ends the session and starts a new one."

    /// Puts the output, input and result sections in the cell, in that order, when they have
    /// content: an empty Section still takes a line in a FlowDocument.
    let placeParts () =
        let parts = [ outputSection; inputSection; resultSection ]
        let attached (s: Section) = obj.ReferenceEquals(s.Parent, section)

        parts
        |> List.iteri (fun i part ->
            if part.Blocks.Count = 0 then
                if attached part then
                    section.Blocks.Remove part |> ignore
            elif not (attached part) then
                match parts |> List.skip (i + 1) |> List.tryFind attached with
                | Some next -> section.Blocks.InsertBefore(next, part)
                | None -> section.Blocks.Add part)

    do
        buildHeader ()

        if not (String.IsNullOrEmpty cell.Code) then
            section.Blocks.Add(codeParagraph ())
        let showActions () =
            actions.Opacity <- if section.IsMouseOver || actions.IsKeyboardFocusWithin then 1.0 else 0.0

        section.MouseEnter.Add(fun _ -> showActions ())
        section.MouseLeave.Add(fun _ -> showActions ())
        actions.IsKeyboardFocusWithinChanged.Add(fun _ -> showActions ())
        updateStatus ()
        renderOutput ()

        // A cell that finished before its view was made: restored, or shown again after a rebuild.
        if cell.State.IsFinished then
            renderResult ()
            shownState <- cell.State

        placeParts ()

    member _.Cell = cell
    member _.Block = section :> Block

    /// The code moved in its file: the link shows the new lines.
    member _.UpdateOrigin() =
        match cell.Origin, originLink with
        | null, _
        | _, null -> ()
        | origin, link -> link.Content <- Echo.origin origin.Path origin.FirstLine origin.LastLine

    /// Highlights the cell for a moment, so that the eye finds it after a scroll.
    member _.Flash() =
        let brush = SolidColorBrush(Palette.Accent.Color, Opacity = 0.0)
        section.Background <- brush
        let fade = Animation.DoubleAnimation(0.25, 0.0, Duration(TimeSpan.FromMilliseconds 900.0))
        fade.Completed.Add(fun _ -> if obj.ReferenceEquals(section.Background, brush) then section.Background <- null)
        brush.BeginAnimation(SolidColorBrush.OpacityProperty, fade)

    /// Shows new output. Fast output arrives in many small parts: one render after the parts
    /// that are waiting shows them all, with one layout.
    member _.UpdateOutput() =
        if not outputPending then
            outputPending <- true

            section.Dispatcher.BeginInvoke(
                Threading.DispatcherPriority.Background,
                Action(fun () ->
                    outputPending <- false
                    renderOutput ()
                    placeParts ())
            )
            |> ignore

    /// Draws the code, the output and the result again with the editor's new fonts and formats
    /// (Palette.FormatsChanged).
    member _.Reformat() =
        drawCode ()

        if not (isNull outputParagraph) then
            Palette.codeFont outputParagraph

        if cell.State.IsFinished then
            renderResult ()

    /// Shows a new state, result or input request.
    member _.Update() =
        renderOutput ()
        renderInput ()

        if cell.State.IsFinished && shownState <> cell.State then
            renderResult ()

        shownState <- cell.State
        placeParts ()
        updateStatus ()

    /// Notebook mode: a cell above ran after this one.
    member _.SetStale(value: bool) =
        if value <> stale then
            stale <- value
            staleBadge.Visibility <- (if value then Visibility.Visible else Visibility.Collapsed)

    /// Notebook mode: the cell's code is in the input box, to run in its place.
    member _.SetEditing(value: bool) =
        editing <- value
        editingBadge.Visibility <- (if value then Visibility.Visible else Visibility.Collapsed)
        updateStatus ()

    /// Refreshes the running time.
    member _.Tick() =
        if cell.State = Running then
            updateStatus ()

    member _.FocusInput() =
        if not (isNull inputBox) then
            inputBox.Focus() |> ignore

    /// The box for the program's input has the keyboard focus.
    member _.InputHasFocus = not (isNull inputBox) && inputBox.IsKeyboardFocusWithin

    /// Enter or Esc in the box for the program's input. They can come as editor commands, not as
    /// keys: ToolWindow.
    member _.InputKey(key: Key) = inputKey key |> ignore
