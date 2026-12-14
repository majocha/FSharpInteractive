/// Results next to the code in F# editors: after Alt+Enter, the end of the sent block shows what it
/// gave ("xs: int list = [1; 2; 3]", an error, an exception), and the block flashes once.
namespace FSharp.Interactive.Editor

open System
open System.Collections.Generic
open System.ComponentModel.Composition
open System.Windows
open System.Windows.Controls
open System.Windows.Media
open System.Windows.Media.Animation
open System.Windows.Shapes

open Microsoft.VisualStudio.Imaging
open Microsoft.VisualStudio.Imaging.Interop
open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.Text.Formatting
open Microsoft.VisualStudio.Utilities

open FSharp.Interactive
open FSharp.Interactive.Logic
open FSharp.Interactive.Ui

module internal InlineLayers =
    [<Literal>]
    let Results = "FSharpInteractiveResults"

    [<Literal>]
    let Flash = "FSharpInteractiveFlash"

    [<Export>]
    [<Name(Results)>]
    [<Order(After = PredefinedAdornmentLayers.Text)>]
    let ResultsLayer: AdornmentLayerDefinition = null

    [<Export>]
    [<Name(Flash)>]
    [<Order(Before = PredefinedAdornmentLayers.Text)>]
    let FlashLayer: AdornmentLayerDefinition = null

/// A sent block and the cell that ran it.
[<AllowNullLiteral>]
type private Entry(span: ITrackingSpan, session: SessionManager, cell: Cell) =
    member _.Span = span
    member _.Session = session

    /// A run in place (notebook mode) puts the new cell here.
    member val Cell = cell with get, set

    /// The chip, made again only when the cell or its session changes. A layout (each key press,
    /// each scroll) only moves it.
    member val Element: FrameworkElement = null with get, set

    /// The cell and the session live longer than the view: the entry stops these when it goes,
    /// or they keep the view.
    member val Subscriptions: IDisposable list = [] with get, set

    member this.Stop() =
        for s in this.Subscriptions do
            s.Dispose()

        this.Subscriptions <- []

/// The inline results of one F# editor view.
[<AllowNullLiteral>]
type InlineResults(view: IWpfTextView) =
    let layer = view.GetAdornmentLayer InlineLayers.Results
    let flashLayer = view.GetAdornmentLayer InlineLayers.Flash
    let entries = List<Entry>()

    let removeWhere (test: Entry -> bool) =
        let gone = entries |> Seq.filter test |> Seq.toArray

        for entry in gone do
            entry.Stop()

        entries.RemoveAll(fun entry -> test entry) |> ignore
        gone.Length

    static let mutable onClick: Cell -> unit = ignore

    /// The tooltip shows at most this many of the last lines of the output.
    let tooltipLines = 40

    /// The last lines of the output. All of a long output would make a very large tooltip.
    let outputTail (cell: Cell) =
        let output = cell.Output
        let before = output.Dropped + max 0 (output.LineCount - tooltipLines)
        let text = output.PlainLines(output.LineCount - tooltipLines, tooltipLines).Trim()

        if before > 0 && text.Length > 0 then
            $"… {before} lines before{Environment.NewLine}{text}"
        else
            text

    /// The values of the run are not in the session now: a reset or a new process came after it,
    /// or its session closed.
    let fromEarlierSession (entry: Entry) =
        let c = entry.Cell

        c.State = Succeeded
        && c.Generation > 0
        && (c.Generation <> entry.Session.Generation
            || not (Sessions.list () |> List.exists (fun s -> obj.ReferenceEquals(s, entry.Session))))

    /// The chip's icon (if any), text, color and tooltip.
    let summary (cell: Cell) : ImageMoniker option * string * Brush * string =
        match cell.State, cell.Result with
        | Queued, _ -> None, "queued", Palette.Dim :> Brush, null
        | Running, _ -> None, "running…", Palette.Dim :> Brush, null
        // The output tells why: stopped, a cell above failed, or the session was reset.
        | Cancelled, _ -> Some KnownMonikers.StatusWarning, (if cell.WasStarted then "stopped" else "not run"), Palette.Warning :> Brush, outputTail cell
        | _, Some r when not (isNull (box r.error)) ->
            let name = r.error.typeName.Substring(r.error.typeName.LastIndexOf('.') + 1)
            Some KnownMonikers.StatusError, $"{name}: {Echo.summary 90 r.error.message}", Palette.Error :> Brush, r.error.text
        | _, Some r when not (isNull r.diagnostics) && r.diagnostics |> Array.exists (fun d -> d.severity = Protocol.Severity.Error) ->
            let d = r.diagnostics |> Array.find (fun d -> d.severity = Protocol.Severity.Error)
            let all = r.diagnostics |> Array.map (fun d -> $"({d.startLine},{d.startColumn + 1}) FS{d.code:D4}: {d.message}")
            Some KnownMonikers.StatusError, $"FS{d.code:D4}: {Echo.summary 90 d.message}", Palette.Error :> Brush, String.Join(Environment.NewLine, all)
        | _, Some r ->
            // `unit` says nothing: printfn and friends show their output instead.
            let values = if isNull r.values then [||] else r.values |> Array.filter (fun v -> v.typeName <> "unit")
            // The first lines only: the summary is the first line of the output.
            let firstOutput = Echo.summary 100 (cell.Output.PlainLines(0, 20))

            let text =
                if values.Length > 0 then
                    let v = values[values.Length - 1]
                    let name = if v.name = "it" then "" else v.name + ": "
                    $"{name}{v.typeName} = {v.text}"
                elif firstOutput.Length > 0 then
                    firstOutput
                else
                    match Echo.split r.echo with
                    | first :: _ -> first.Text
                    | [] -> Echo.elapsed r.elapsedMilliseconds

            let tooltip =
                [ r.echo; outputTail cell ] |> List.filter (String.IsNullOrWhiteSpace >> not) |> String.concat (Environment.NewLine + Environment.NewLine)

            Some KnownMonikers.StatusOK, Echo.summary 100 text, Palette.Success :> Brush, tooltip
        | _, None -> None, "", Palette.Dim :> Brush, null

    let element (entry: Entry) =
        let cell = entry.Cell
        let icon, text, brush, tooltip = summary cell
        let earlier = fromEarlierSession entry

        let block =
            TextBlock(
                Text = text,
                Foreground = brush,
                FontFamily = Palette.CodeFont,
                FontSize = max 9.0 (Palette.CodeSize - 1.0),
                FontStyle = FontStyles.Italic,
                VerticalAlignment = VerticalAlignment.Center
            )

        let content = StackPanel(Orientation = Orientation.Horizontal)

        match icon with
        | Some moniker ->
            content.Children.Add(CrispImage(Moniker = moniker, Width = 12.0, Height = 12.0, Margin = Thickness(0.0, 0.0, 5.0, 0.0), VerticalAlignment = VerticalAlignment.Center))
            |> ignore
        | None -> ()

        content.Children.Add block |> ignore

        // As the cell bar says it: the value shows what the code gave, but the session does not have it now.
        let earlierNote = "It ran in an earlier session: its values are not in the session now. Run it again."

        if earlier then
            content.Children.Add(TextBlock(Text = "earlier session", Foreground = Palette.Dim, FontSize = max 8.0 (Palette.CodeSize - 3.0), Margin = Thickness(8.0, 0.0, 0.0, 0.0), VerticalAlignment = VerticalAlignment.Center))
            |> ignore

        let border =
            Border(
                Child = content,
                Background = Palette.ChipBackground,
                CornerRadius = CornerRadius 3.0,
                Padding = Thickness(6.0, 0.0, 6.0, 0.0),
                Opacity = (if earlier then 0.55 else 0.9)
            )

        let tooltip =
            match earlier, String.IsNullOrWhiteSpace tooltip with
            | true, true -> earlierNote
            | true, false -> earlierNote + Environment.NewLine + Environment.NewLine + tooltip
            | false, _ -> tooltip

        if not (String.IsNullOrWhiteSpace tooltip) then
            border.ToolTip <- TextBlock(Text = tooltip, FontFamily = Palette.CodeFont, MaxWidth = 900.0, TextWrapping = TextWrapping.Wrap)

        // The chip is a link only while a transcript has its cell. The check is at each hover,
        // because Clear, Delete or a run in place removes the cell and does not render the chip
        // again. Do not set `Cursor`: its class handler handles QueryCursor before this one.
        border.QueryCursor.Add(fun e ->
            if (Sessions.ofCell entry.Cell).IsSome then
                e.Cursor <- Input.Cursors.Hand
                e.Handled <- true)

        // The press too: else the editor moves the caret and starts a selection first.
        border.MouseLeftButtonDown.Add(fun e -> if (Sessions.ofCell entry.Cell).IsSome then e.Handled <- true)

        border.MouseLeftButtonUp.Add(fun e ->
            if (Sessions.ofCell entry.Cell).IsSome then
                e.Handled <- true
                onClick entry.Cell)

        border

    let render () =
        layer.RemoveAllAdornments()

        if Settings.current.InlineResults && not view.IsClosed && not (isNull view.TextViewLines) then
            let snapshot = view.TextSnapshot

            for entry in entries do
                let span = entry.Span.GetSpan snapshot
                let last = snapshot.GetLineFromPosition(max span.Start.Position (span.End.Position - (if span.Length > 0 then 1 else 0)))

                match view.TextViewLines.GetTextViewLineContainingBufferPosition last.End with
                | null -> ()
                | line when line.VisibilityState <> VisibilityState.Unattached ->
                    if isNull entry.Element then
                        entry.Element <- element entry

                    let e = entry.Element
                    e.Measure(Size(Double.PositiveInfinity, Double.PositiveInfinity))
                    Canvas.SetLeft(e, line.TextRight + 24.0)
                    Canvas.SetTop(e, line.TextTop + (line.TextHeight - e.DesiredSize.Height) / 2.0)
                    layer.AddAdornment(AdornmentPositioningBehavior.TextRelative, Nullable(SnapshotSpan(last.Start, last.End)), entry, e, null) |> ignore
                | _ -> ()

    /// The cell or the session changed: the chip is made again.
    let refresh (entry: Entry) =
        entry.Element <- null
        render ()

    let refreshAll () =
        for entry in entries do
            entry.Element <- null

        render ()

    /// `fresh` runs the same block again: the same code from the same lines. Edited code is not
    /// this block's code.
    let sameRun (old: Cell) (fresh: Cell) =
        not (obj.ReferenceEquals(old, fresh))
        && fresh.Code = old.Code
        && not (isNull old.Origin)
        && not (isNull fresh.Origin)
        && String.Equals(fresh.Origin.Path, old.Origin.Path, StringComparison.OrdinalIgnoreCase)
        && fresh.Origin.FirstLine = old.Origin.FirstLine
        && fresh.Origin.LastLine = old.Origin.LastLine

    /// The session events come on the UI thread.
    let rec watch (entry: Entry) =
        let follow (fresh: Cell) =
            entry.Cell <- fresh
            watch entry
            refresh entry

        entry.Stop()

        entry.Subscriptions <-
            [ entry.Cell.Changed.Subscribe(fun () -> refresh entry)
              // A reset or a new process: the values of the run are gone.
              entry.Session.StateChanged.Subscribe(fun _ -> refresh entry)
              // Run again from the window, in place (notebook mode) or as a new cell (Run again,
              // or the link after a reset): the result follows the new cell.
              entry.Session.CellReplaced.Subscribe(fun (old, fresh) ->
                  if obj.ReferenceEquals(old, entry.Cell) && fresh.Code = old.Code then follow fresh)
              entry.Session.CellAdded.Subscribe(fun fresh -> if sameRun entry.Cell fresh then follow fresh) ]

    let flash (span: SnapshotSpan) =
        try
            match view.TextViewLines.GetMarkerGeometry span with
            | null -> ()
            | geometry ->
                let path = Path(Data = geometry, Fill = Palette.Accent, Opacity = 0.0, IsHitTestVisible = false)
                flashLayer.AddAdornment(AdornmentPositioningBehavior.TextRelative, Nullable span, null, path, null) |> ignore
                let fade = DoubleAnimation(0.28, 0.0, Duration(TimeSpan.FromMilliseconds 700.0), FillBehavior = FillBehavior.Stop)
                fade.Completed.Add(fun _ -> flashLayer.RemoveAdornment path)
                path.BeginAnimation(UIElement.OpacityProperty, fade)
        with e ->
            Log.exn "flash" e

    do
        view.LayoutChanged.Add(fun _ -> render ())

        // Editing the code makes its result stale. The buffer, the settings, the theme and the
        // sessions live longer than the view: the view stops these subscriptions when it closes.
        let bufferChanged =
            view.TextBuffer.Changed.Subscribe(fun e ->
                let gone =
                    removeWhere (fun entry ->
                        let span = entry.Span.GetSpan e.After
                        e.Changes |> Seq.exists (fun c -> c.NewSpan.IntersectsWith span.Span || (c.NewSpan.Start >= span.Start.Position && c.NewSpan.Start <= span.End.Position)))

                if gone > 0 then render ())

        let later () = view.VisualElement.Dispatcher.BeginInvoke(Action refreshAll) |> ignore
        let settingsChanged = Settings.Changed.Subscribe(fun _ -> later ())
        let themeChanged = Palette.Changed.Subscribe(fun () -> later ())
        // A closed session: its runs are from an earlier session.
        let sessionsChanged = Sessions.Changed.Subscribe(fun () -> later ())

        view.Closed.Add(fun _ ->
            bufferChanged.Dispose()
            settingsChanged.Dispose()
            themeChanged.Dispose()
            sessionsChanged.Dispose()
            removeWhere (fun _ -> true) |> ignore)

    /// What clicking a result does: show the cell in the window.
    static member OnClick
        with get () = onClick
        and set v = onClick <- v

    static member TryGet(view: ITextView) =
        match view.Properties.TryGetProperty<InlineResults> typeof<InlineResults> with
        | true, r -> r
        | _ -> null

    /// `span` was sent to `session` as `cell`.
    member _.Sent(session: SessionManager, cell: Cell, span: SnapshotSpan) =
        let tracking = span.Snapshot.CreateTrackingSpan(span.Span, SpanTrackingMode.EdgeExclusive)
        removeWhere (fun e -> (e.Span.GetSpan span.Snapshot).IntersectsWith span) |> ignore
        let entry = Entry(tracking, session, cell)
        watch entry
        entries.Add entry
        flash span
        render ()

    member _.Clear() =
        removeWhere (fun _ -> true) |> ignore
        render ()

[<Export(typeof<IWpfTextViewCreationListener>)>]
[<ContentType(ContentTypes.FSharp)>]
[<TextViewRole(PredefinedTextViewRoles.Document)>]
type internal InlineResultsListener() =
    interface IWpfTextViewCreationListener with
        member _.TextViewCreated(view: IWpfTextView) =
            view.Properties.GetOrCreateSingletonProperty(typeof<InlineResults>, fun () -> InlineResults(view)) |> ignore
