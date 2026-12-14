/// Cells in F# scripts (Logic/ScriptCells.fs): a bar after each `// %%` line with the commands
/// of the cell and the state of its last run: the run number, success or error, and the marks
/// "stale" (a cell above ran after it), "edited" (the code changed since it ran) and "earlier
/// session" (the session was reset since).
namespace FSharp.Interactive.Editor

open System
open System.Collections.Generic
open System.ComponentModel.Composition
open System.Windows
open System.Windows.Controls
open System.Windows.Media

open Microsoft.VisualStudio.Imaging
open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.Text.Formatting
open Microsoft.VisualStudio.Utilities

open FSharp.Interactive
open FSharp.Interactive.Logic
open FSharp.Interactive.Ui

module internal CellBarLayer =
    [<Literal>]
    let Name = "FSharpInteractiveCellBar"

    [<Export>]
    [<Name(Name)>]
    [<Order(After = PredefinedAdornmentLayers.Text)>]
    let Layer: AdornmentLayerDefinition = null

/// What a command of the bar runs.
type CellRun =
    /// The cell.
    | One
    /// The cell, then the caret goes to the next cell.
    | OneAndNext
    /// The cells from the first one to this one, in order. It stops at the first that fails.
    | ToHere
    /// All the cells, in order. It stops at the first that fails.
    | All
    /// The cell, in the debugger.
    | Debug

/// One run of a cell: the lines that ran (they move with edits), the cell in the session, the
/// code as it was, and the session that ran it.
[<AllowNullLiteral>]
type CellRunRecord(span: ITrackingSpan, session: SessionManager, cell: Cell, code: string) =
    member _.Span = span
    member _.Session = session
    member val Cell = cell with get, set
    member _.Code = code
    /// The session generation when the cell finished; -1 until then.
    member val Generation = -1 with get, set
    /// The subscription to the changes of the cell. The cell lives in the session, longer than
    /// the editor: the record stops it when it goes.
    member val Subscription: IDisposable = null with get, set

    member this.Watch(cell: Cell, changed: unit -> unit) =
        this.Stop()
        this.Subscription <- cell.Changed.Subscribe changed

    member this.Stop() =
        if not (isNull this.Subscription) then
            this.Subscription.Dispose()
            this.Subscription <- null

[<AllowNullLiteral>]
type CellBar(view: IWpfTextView) =
    let layer = view.GetAdornmentLayer CellBarLayer.Name
    let runs = List<CellRunRecord>()
    let mutable cached: (ITextSnapshot * string[] * ScriptCells.ScriptCell list) option = None

    static let mutable onRun: IWpfTextView -> int -> CellRun -> unit = fun _ _ _ -> ()
    static let replaced = Event<Cell * Cell>()
    static let sessionChanged = Event<unit>()

    let normalize (code: string) = code.Replace("\r\n", "\n").Trim()

    /// The file of the script; null for a buffer without a file.
    let scriptPath () =
        match view.TextBuffer.Properties.TryGetProperty<ITextDocument> typeof<ITextDocument> with
        | true, document -> document.FilePath
        | _ -> null

    /// Script cells are only in scripts. The other F# files do no work for them.
    let isScript () =
        match scriptPath () with
        | null -> false
        | path -> path.EndsWith(".fsx", StringComparison.OrdinalIgnoreCase)

    /// The session that the script runs in now. The package makes the sessions; an editor can
    /// open before that (null).
    let scriptSession () = Sessions.forScript (scriptPath ())

    /// The run is from the session that has the values now: the script's session, not reset since.
    let isLive (r: CellRunRecord) =
        r.Generation >= 0 && r.Generation = r.Session.Generation && obj.ReferenceEquals(r.Session, scriptSession ())

    let link (text: string) (tooltip: string) (moniker: Microsoft.VisualStudio.Imaging.Interop.ImageMoniker option) (action: unit -> unit) =
        let content = StackPanel(Orientation = Orientation.Horizontal)

        match moniker with
        | Some m ->
            content.Children.Add(CrispImage(Moniker = m, Width = 12.0, Height = 12.0, Margin = Thickness(0.0, 0.0, 3.0, 0.0), VerticalAlignment = VerticalAlignment.Center))
            |> ignore
        | None -> ()

        let label = TextBlock(Text = text, Foreground = Palette.Accent, VerticalAlignment = VerticalAlignment.Center)
        content.Children.Add label |> ignore

        let border =
            Border(Child = content, Padding = Thickness(4.0, 0.0, 4.0, 0.0), Background = Brushes.Transparent, Cursor = Input.Cursors.Hand, ToolTip = tooltip)

        border.MouseEnter.Add(fun _ -> label.TextDecorations <- TextDecorations.Underline)
        border.MouseLeave.Add(fun _ -> label.TextDecorations <- null)

        border.MouseLeftButtonUp.Add(fun e ->
            e.Handled <- true
            action ())

        border

    let badge (text: string) (brush: Brush) (tooltip: string) =
        Border(
            Child = TextBlock(Text = text, FontSize = max 8.0 (Palette.CodeSize - 3.0), Foreground = brush),
            BorderBrush = brush,
            BorderThickness = Thickness 1.0,
            CornerRadius = CornerRadius 3.0,
            Padding = Thickness(4.0, 0.0, 4.0, 0.0),
            Margin = Thickness(6.0, 0.0, 0.0, 0.0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tooltip
        )

    /// The state of the last run: icon, text, color, tooltip.
    let status (r: CellRunRecord) =
        let c = r.Cell
        let elapsed = if c.State.IsFinished then (match c.Result with Some res -> " · " + Echo.elapsed res.elapsedMilliseconds | None -> "") else ""

        match c.State with
        | Queued -> None, $"[{c.Number}] queued", Palette.Dim :> Brush
        | Running -> None, $"[{c.Number}] running…", Palette.Dim :> Brush
        | Cancelled -> Some KnownMonikers.StatusWarning, $"[{c.Number}] " + (if c.WasStarted then "stopped" else "not run"), Palette.Warning :> Brush
        | Failed -> Some KnownMonikers.StatusError, $"[{c.Number}] failed{elapsed}", Palette.Error :> Brush
        | Succeeded -> Some KnownMonikers.StatusOK, $"[{c.Number}]{elapsed}", Palette.Dim :> Brush

    /// The text, its lines and its cells, for the current snapshot.
    member _.Current =
        let snapshot = view.TextSnapshot

        match cached with
        | Some(s, lines, cells) when obj.ReferenceEquals(s, snapshot) -> lines, cells
        | _ ->
            let lines = [| for l in snapshot.Lines -> l.GetText() |]
            let cells = ScriptCells.cells lines
            cached <- Some(snapshot, lines, cells)
            lines, cells

    /// The last run of each cell (null when it did not run), by the line where the run starts now.
    member this.LastRuns() : CellRunRecord[] =
        let _, cells = this.Current
        let snapshot = view.TextSnapshot
        let last: CellRunRecord[] = Array.zeroCreate cells.Length

        for r in runs do
            let line = snapshot.GetLineNumberFromPosition((r.Span.GetStartPoint snapshot).Position)

            match ScriptCells.at cells line with
            // On a tie (the same cell), the later record wins: it has the code that ran. The
            // records are in the order of the runs. The numbers are not, because each session
            // has its own numbers.
            | Some i -> last[i] <- r
            | None -> ()

        last

    /// The session cell of the cell's last run, for a run in its place (notebook mode); or null.
    member this.Previous(index: int) : Cell =
        match this.LastRuns() |> Array.tryItem index with
        | Some r when not (isNull r) -> r.Cell
        | _ -> null

    /// The span of the cell's code.
    member this.SpanOf(cell: ScriptCells.ScriptCell) =
        let snapshot = view.TextSnapshot
        SnapshotSpan(snapshot.GetLineFromLineNumber(cell.First).Start, snapshot.GetLineFromLineNumber(cell.Last).End)

    member this.Render() =
        layer.RemoveAllAdornments()

        if Settings.current.ScriptCells && not view.IsClosed && not (isNull view.TextViewLines) && isScript () then
            let lines, cells = this.Current

            if not cells.IsEmpty then
                let last = this.LastRuns()
                let snapshot = view.TextSnapshot

                // A cell is stale when a cell above it ran after it, in this session.
                let numbers =
                    last
                    |> Array.map (fun r ->
                        if isNull r || not (isLive r) || (r.Cell.State <> Succeeded && r.Cell.State <> Failed) then -1 else r.Cell.Number)

                let stale = Notebook.stale numbers
                let current = scriptSession ()
                let firstBar = cells |> List.tryFindIndex (fun c -> c.Marker >= 0)

                cells
                |> List.iteri (fun i cell ->
                    if cell.Marker >= 0 then
                        let markerLine = snapshot.GetLineFromLineNumber cell.Marker

                        match view.TextViewLines.GetTextViewLineContainingBufferPosition markerLine.Start with
                        | null -> ()
                        | line when line.VisibilityState <> VisibilityState.Unattached ->
                            let bar = StackPanel(Orientation = Orientation.Horizontal, Opacity = 0.9)
                            System.Windows.Documents.TextElement.SetFontSize(bar, max 9.0 (Palette.CodeSize - 2.0))

                            if ScriptCells.hasCode lines cell then
                                let keys = if Settings.current.ScriptCellKeys then " (Ctrl+Enter)" else ""
                                bar.Children.Add(link "Run" $"Run the cell{keys}" (Some KnownMonikers.Run) (fun () -> onRun view i One)) |> ignore

                                if i > 0 then
                                    bar.Children.Add(link "Run to here" "Run the cells from the first one to this one, in order" None (fun () -> onRun view i ToHere))
                                    |> ignore

                                bar.Children.Add(link "Debug" "Run the cell in the debugger" None (fun () -> onRun view i Debug)) |> ignore

                            // With more than one session: the session of the script, on the first bar.
                            if Some i = firstBar && Sessions.count () > 1 && not (isNull current) then
                                let name = TextBlock(Text = $"in {current.Name}", Foreground = Palette.Dim, Margin = Thickness(8.0, 0.0, 0.0, 0.0), VerticalAlignment = VerticalAlignment.Center)
                                name.ToolTip <- "The session that this script runs in. To change it, right-click > F# Interactive Session."
                                bar.Children.Add name |> ignore

                            match last[i] with
                            | null -> ()
                            | r ->
                                let icon, text, brush = status r
                                let state = StackPanel(Orientation = Orientation.Horizontal, Margin = Thickness(8.0, 0.0, 0.0, 0.0))

                                match icon with
                                | Some m ->
                                    state.Children.Add(CrispImage(Moniker = m, Width = 12.0, Height = 12.0, Margin = Thickness(0.0, 0.0, 4.0, 0.0), VerticalAlignment = VerticalAlignment.Center))
                                    |> ignore
                                | None -> ()

                                state.Children.Add(TextBlock(Text = text, Foreground = brush, VerticalAlignment = VerticalAlignment.Center)) |> ignore
                                bar.Children.Add state |> ignore

                                if r.Cell.State.IsFinished && r.Generation >= 0 && not (obj.ReferenceEquals(r.Session, current)) then
                                    bar.Children.Add(badge "other session" Palette.Dim $"It ran in {r.Session.Name}. The script runs in another session now: run it again there.")
                                    |> ignore
                                elif r.Cell.State.IsFinished && r.Generation >= 0 && not (isLive r) then
                                    bar.Children.Add(badge "earlier session" Palette.Dim "It ran in an earlier session: its values are not in this session. Run it again.")
                                    |> ignore
                                elif stale[i] then
                                    bar.Children.Add(
                                        badge "stale" Palette.Warning "A cell above this one ran after it, so its values can be out of date. Run it again, or Run to here."
                                    )
                                    |> ignore

                                if cell.First <= cell.Last && normalize ((this.SpanOf cell).GetText()) <> normalize r.Code then
                                    bar.Children.Add(badge "edited" Palette.Accent "The code changed after it ran.") |> ignore

                            if bar.Children.Count > 0 then
                                bar.Measure(Size(Double.PositiveInfinity, Double.PositiveInfinity))
                                Canvas.SetLeft(bar, line.TextRight + 16.0)
                                Canvas.SetTop(bar, line.TextTop + (line.TextHeight - bar.DesiredSize.Height) / 2.0)
                                layer.AddAdornment(AdornmentPositioningBehavior.TextRelative, Nullable markerLine.Extent, null, bar, null) |> ignore
                        | _ -> ())

    /// `span` ran as `cell`. It counts as a run of a script cell when it is all the code of one.
    member this.Sent(session: SessionManager, cell: Cell, span: SnapshotSpan) =
        let _, cells = this.Current
        let snapshot = span.Snapshot
        let first = snapshot.GetLineNumberFromPosition span.Start.Position
        let last = snapshot.GetLineNumberFromPosition(max span.Start.Position (span.End.Position - (if span.Length > 0 then 1 else 0)))

        match ScriptCells.at cells first with
        | Some i when cells[i].First = first && cells[i].Last = last ->
            let record = CellRunRecord(snapshot.CreateTrackingSpan(span.Span, SpanTrackingMode.EdgeExclusive), session, cell, span.GetText())
            runs.Add record

            let update () =
                if record.Generation < 0 && record.Cell.State.IsFinished then
                    record.Generation <- session.Generation

                view.VisualElement.Dispatcher.BeginInvoke(Action(fun () -> this.Render())) |> ignore

            record.Watch(cell, update)
            this.Prune()
            update ()
        | _ -> ()

    /// The cell that took the place of `old` (notebook mode in the window). A run from this
    /// editor has its own record already; a run from the window takes over the old record.
    member this.Replaced(old: Cell, fresh: Cell) =
        let mutable any = false
        let ownRun = runs |> Seq.exists (fun r -> obj.ReferenceEquals(r.Cell, fresh))

        if not ownRun then
            for r in runs do
                if obj.ReferenceEquals(r.Cell, old) then
                    r.Cell <- fresh
                    r.Generation <- -1
                    any <- true

                    r.Watch(fresh, fun () ->
                        if r.Generation < 0 && fresh.State.IsFinished then
                            r.Generation <- r.Session.Generation

                        view.VisualElement.Dispatcher.BeginInvoke(Action(fun () -> this.Render())) |> ignore)

        if any then this.Render()

    /// Keeps only the last run of each cell, from a session that still exists. Each run keeps its
    /// cell and the output of the cell.
    member this.Prune() =
        let sessions = Sessions.list ()
        let keep = HashSet<CellRunRecord>(this.LastRuns() |> Seq.filter (fun r -> not (isNull r)), HashIdentity.Reference)

        for r in runs |> Seq.toArray do
            if not (keep.Contains r) || not (sessions |> Seq.exists (fun s -> obj.ReferenceEquals(s, r.Session))) then
                r.Stop()
                runs.Remove r |> ignore

    /// The view closed: the runs stop their subscriptions.
    member _.Close() =
        for r in runs do
            r.Stop()

        runs.Clear()

    /// A cell took the place of another in the window (notebook mode); the package sends it.
    static member NotifyReplaced(old: Cell, fresh: Cell) = replaced.Trigger((old, fresh))

    static member ReplacedEvent = replaced.Publish

    /// The session changed its state: after a reset, the runs are from an earlier session.
    static member NotifySessionChanged() = sessionChanged.Trigger()

    static member SessionChangedEvent = sessionChanged.Publish

    /// What the commands of the bar do (Commands.fs).
    static member OnRun
        with get () = onRun
        and set v = onRun <- v

    static member TryGet(view: ITextView) =
        match view.Properties.TryGetProperty<CellBar> typeof<CellBar> with
        | true, bar -> bar
        | _ -> null

[<Export(typeof<IWpfTextViewCreationListener>)>]
[<ContentType(ContentTypes.FSharp)>]
[<TextViewRole(PredefinedTextViewRoles.Document)>]
type internal CellBarListener() =
    interface IWpfTextViewCreationListener with
        member _.TextViewCreated(view: IWpfTextView) =
            let bar = view.Properties.GetOrCreateSingletonProperty(typeof<CellBar>, fun () -> CellBar(view))
            view.LayoutChanged.Add(fun _ -> bar.Render())

            let replaced = CellBar.ReplacedEvent.Subscribe(fun (old, fresh) ->
                view.VisualElement.Dispatcher.BeginInvoke(Action(fun () -> bar.Replaced(old, fresh))) |> ignore)

            let render () = view.VisualElement.Dispatcher.BeginInvoke(Action(fun () -> bar.Render())) |> ignore
            let settings = Settings.Changed.Subscribe(fun _ -> render ())
            let session = CellBar.SessionChangedEvent.Subscribe(fun () -> render ())
            let sessions =
                Sessions.Changed.Subscribe(fun () ->
                    view.VisualElement.Dispatcher.BeginInvoke(Action(fun () ->
                        bar.Prune()
                        bar.Render())) |> ignore)

            view.Closed.Add(fun _ ->
                bar.Close()
                replaced.Dispose()
                settings.Dispose()
                session.Dispose()
                sessions.Dispose())
