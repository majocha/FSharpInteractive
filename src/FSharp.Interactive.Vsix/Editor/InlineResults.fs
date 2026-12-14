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

type private Entry = { Span: ITrackingSpan; Cell: Cell; Subscription: IDisposable }

/// The inline results of one F# editor view.
[<AllowNullLiteral>]
type InlineResults(view: IWpfTextView) =
    let layer = view.GetAdornmentLayer InlineLayers.Results
    let flashLayer = view.GetAdornmentLayer InlineLayers.Flash
    let entries = List<Entry>()

    // The cells belong to the sessions and live longer than the view: an entry stops its
    // subscription when it goes, or the cell keeps the view.
    let removeWhere (test: Entry -> bool) =
        let gone = entries |> Seq.filter test |> Seq.toArray

        for entry in gone do
            entry.Subscription.Dispose()

        entries.RemoveAll(fun entry -> test entry) |> ignore
        gone.Length

    static let mutable onClick: Cell -> unit = ignore

    /// The chip's icon (if any), text, color and tooltip.
    let summary (cell: Cell) : ImageMoniker option * string * Brush * string =
        match cell.State, cell.Result with
        | Queued, _ -> None, "queued", Palette.Dim :> Brush, null
        | Running, _ -> None, "running…", Palette.Dim :> Brush, null
        | Cancelled, _ -> Some KnownMonikers.StatusWarning, "stopped", Palette.Warning :> Brush, null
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
            let output = cell.Output.PlainText.Trim()

            let text =
                if values.Length > 0 then
                    let v = values[values.Length - 1]
                    let name = if v.name = "it" then "" else v.name + ": "
                    $"{name}{v.typeName} = {v.text}"
                elif output.Length > 0 then
                    output
                else
                    match Echo.split r.echo with
                    | first :: _ -> first.Text
                    | [] -> Echo.elapsed r.elapsedMilliseconds

            let tooltip =
                [ r.echo; output ] |> List.filter (String.IsNullOrWhiteSpace >> not) |> String.concat (Environment.NewLine + Environment.NewLine)

            Some KnownMonikers.StatusOK, Echo.summary 100 text, Palette.Success :> Brush, tooltip
        | _, None -> None, "", Palette.Dim :> Brush, null

    let element (cell: Cell) =
        let icon, text, brush, tooltip = summary cell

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

        let border =
            Border(
                Child = content,
                Background = Palette.ChipBackground,
                CornerRadius = CornerRadius 3.0,
                Padding = Thickness(6.0, 0.0, 6.0, 0.0),
                Opacity = 0.9
            )

        if not (String.IsNullOrWhiteSpace tooltip) then
            border.ToolTip <- TextBlock(Text = tooltip, FontFamily = Palette.CodeFont, MaxWidth = 900.0, TextWrapping = TextWrapping.Wrap)

        // The chip is a link only while a transcript has its cell. The check is at each hover,
        // because Clear, Delete or a run in place removes the cell and does not render the chip
        // again. Do not set `Cursor`: its class handler handles QueryCursor before this one.
        border.QueryCursor.Add(fun e ->
            if (Sessions.ofCell cell).IsSome then
                e.Cursor <- Input.Cursors.Hand
                e.Handled <- true)

        border.MouseLeftButtonUp.Add(fun e ->
            if (Sessions.ofCell cell).IsSome then
                e.Handled <- true
                onClick cell)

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
                    let e = element entry.Cell
                    e.Measure(Size(Double.PositiveInfinity, Double.PositiveInfinity))
                    Canvas.SetLeft(e, line.TextRight + 24.0)
                    Canvas.SetTop(e, line.TextTop + (line.TextHeight - e.DesiredSize.Height) / 2.0)
                    layer.AddAdornment(AdornmentPositioningBehavior.TextRelative, Nullable(SnapshotSpan(last.Start, last.End)), entry, e, null) |> ignore
                | _ -> ()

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

        // Editing the code makes its result stale. The buffer and the settings live longer than
        // the view: the view stops these subscriptions when it closes.
        let bufferChanged =
            view.TextBuffer.Changed.Subscribe(fun e ->
                let gone =
                    removeWhere (fun entry ->
                        let span = entry.Span.GetSpan e.After
                        e.Changes |> Seq.exists (fun c -> c.NewSpan.IntersectsWith span.Span || (c.NewSpan.Start >= span.Start.Position && c.NewSpan.Start <= span.End.Position)))

                if gone > 0 then render ())

        let settingsChanged =
            Settings.Changed.Subscribe(fun _ -> view.VisualElement.Dispatcher.BeginInvoke(Action render) |> ignore)

        view.Closed.Add(fun _ ->
            bufferChanged.Dispose()
            settingsChanged.Dispose()
            removeWhere (fun _ -> true) |> ignore)

    /// What clicking a result does: show the cell in the window.
    static member OnClick
        with get () = onClick
        and set v = onClick <- v

    static member TryGet(view: ITextView) =
        match view.Properties.TryGetProperty<InlineResults> typeof<InlineResults> with
        | true, r -> r
        | _ -> null

    /// `span` was sent as `cell`.
    member _.Sent(cell: Cell, span: SnapshotSpan) =
        let tracking = span.Snapshot.CreateTrackingSpan(span.Span, SpanTrackingMode.EdgeExclusive)
        removeWhere (fun e -> (e.Span.GetSpan span.Snapshot).IntersectsWith span) |> ignore
        entries.Add { Span = tracking; Cell = cell; Subscription = cell.Changed.Subscribe(fun () -> render ()) }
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
