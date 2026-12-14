/// Find in the transcript: the matches of a query in the document's text, a highlight over each,
/// and the current one scrolled into view. Text in tables, trees and charts is not searched.
module FSharp.Interactive.Ui.TranscriptFind

open System
open System.Text
open System.Windows
open System.Windows.Controls
open System.Windows.Documents
open System.Windows.Media
open FSharp.Interactive
open FSharp.Interactive.Logic

/// The most matches that are found and highlighted.
let limit = 1000

/// The document's text, and the text pointer where each piece (a run of text) of it starts.
type private TextIndex = { text: string; starts: int[]; pointers: TextPointer[] }

let private index (document: FlowDocument) =
    let text = StringBuilder()
    let starts = ResizeArray()
    let pointers = ResizeArray()
    let mutable p = document.ContentStart

    while not (isNull p) do
        match p.GetPointerContext LogicalDirection.Forward with
        | TextPointerContext.Text ->
            let run = p.GetTextInRun LogicalDirection.Forward
            starts.Add text.Length
            pointers.Add p
            text.Append run |> ignore
            p <- p.GetPositionAtOffset run.Length
        | TextPointerContext.None -> p <- null
        | context ->
            // A match does not go over the end of a line.
            match p.GetAdjacentElement LogicalDirection.Forward with
            | :? LineBreak when context = TextPointerContext.ElementStart -> text.Append '\n' |> ignore
            | :? Block when context = TextPointerContext.ElementEnd -> text.Append '\n' |> ignore
            | _ -> ()

            p <- p.GetNextContextPosition LogicalDirection.Forward

    { text = text.ToString(); starts = starts.ToArray(); pointers = pointers.ToArray() }

/// The pointer at a text offset; for the end of a match, after the last character.
let private pointerAt (ix: TextIndex) (offset: int) (isEnd: bool) =
    let struct (i, local) = TextSearch.locate ix.starts (if isEnd then offset - 1 else offset)
    if i < 0 then null else ix.pointers[i].GetPositionAtOffset(if isEnd then local + 1 else local)

// The visual that lays out the document's text (FlowDocumentView, an internal type).
let rec private textView (v: DependencyObject) : FrameworkElement =
    let mutable found = null

    for i in 0 .. VisualTreeHelper.GetChildrenCount v - 1 do
        if isNull found then
            match VisualTreeHelper.GetChild(v, i) with
            | :? FrameworkElement as e when e.GetType().Name = "FlowDocumentView" -> found <- e
            | child -> found <- textView child

    found

/// The end of the selection (or the point of the last click) in `viewer`'s coordinates, below its
/// line, when it is in view. A menu that the keyboard opens goes there.
let selectionPoint (viewer: FlowDocumentScrollViewer) =
    match viewer.Selection, textView viewer with
    | null, _
    | _, null -> None
    | selection, scope ->
        let r = selection.End.GetCharacterRect LogicalDirection.Backward

        if r.IsEmpty then
            None
        else
            let p = scope.TransformToAncestor(viewer).Transform r.BottomLeft
            if p.X >= 0.0 && p.Y >= 0.0 && p.X <= viewer.ActualWidth && p.Y <= viewer.ActualHeight then Some p else None

let private brush (alpha: byte) =
    let b = SolidColorBrush(Color.FromArgb(alpha, 0xF2uy, 0xA6uy, 0x0Duy))
    b.Freeze()
    b

let private matchBrush = brush 70uy
let private currentBrush = brush 150uy

let private currentPen =
    let p = Pen(brush 255uy, 1.0)
    p.Freeze()
    p

/// The rectangle of a match in `scope`'s coordinates; empty when it is not laid out.
let private bounds (s: TextPointer, e: TextPointer) =
    let a = s.GetCharacterRect LogicalDirection.Forward
    let b = e.GetCharacterRect LogicalDirection.Backward

    if a.IsEmpty || b.IsEmpty then Rect.Empty
    elif abs (a.Top - b.Top) < 1.0 && b.Left > a.Left then Rect(a.Left, a.Top, b.Left - a.Left, max a.Height b.Height)
    // The match goes on to the next line (wrapped text): its first part.
    else Rect(a.Left, a.Top, 8.0, a.Height)

/// Draws the highlights over the transcript.
[<AllowNullLiteral>]
type private Highlights(viewer: FlowDocumentScrollViewer) =
    inherit Adorner(viewer)

    member val Ranges: (TextPointer * TextPointer)[] = [||] with get, set
    member val Current = -1 with get, set
    member val Viewport = Rect.Empty with get, set

    override this.OnRender(dc: DrawingContext) =
        try
            let scope = textView viewer

            if not (isNull scope) && this.Ranges.Length > 0 && not this.Viewport.IsEmpty then
                let transform = scope.TransformToAncestor viewer
                dc.PushClip(RectangleGeometry this.Viewport)

                // The ranges are in the order of the document, and a scroll or new output draws
                // again: measure only the ranges near the viewport, not all of them.
                let ranges = this.Ranges
                let place i = let r = bounds ranges[i] in if r.IsEmpty then r else transform.TransformBounds r
                let mutable lo = 0
                let mutable hi = ranges.Length

                while lo < hi do
                    let mid = (lo + hi) / 2
                    let r = place mid

                    if r.IsEmpty || r.Bottom < this.Viewport.Top then lo <- mid + 1 else hi <- mid

                let mutable i = max 0 (lo - 1)
                let mutable past = false

                while i < ranges.Length && not past do
                    let r = place i

                    if not r.IsEmpty then
                        if r.Top > this.Viewport.Bottom then
                            past <- true
                        elif r.IntersectsWith this.Viewport then
                            if i = this.Current then
                                dc.DrawRectangle(currentBrush, currentPen, r)
                            else
                                dc.DrawRectangle(matchBrush, null, r)

                    i <- i + 1

                dc.Pop()
        with e ->
            Log.exn "find highlights" e

/// Finds text in the transcript of `viewer`; `scroller` is its scroll viewer, once it is there.
type Finder(viewer: FlowDocumentScrollViewer, scroller: unit -> ScrollViewer) =
    let mutable query = ""
    let mutable ranges: (TextPointer * TextPointer)[] = [||]
    let mutable current = -1
    let mutable highlights: Highlights = null

    let viewport () =
        match scroller () with
        | null -> Rect(0.0, 0.0, viewer.ActualWidth, viewer.ActualHeight)
        | s when s.IsDescendantOf viewer -> s.TransformToAncestor(viewer).TransformBounds(Rect(0.0, 0.0, s.ViewportWidth, s.ViewportHeight))
        | _ -> Rect.Empty

    let redraw () =
        if isNull highlights then
            match AdornerLayer.GetAdornerLayer viewer with
            | null -> ()
            | layer ->
                highlights <- Highlights(viewer, IsHitTestVisible = false)
                layer.Add highlights

        if not (isNull highlights) then
            highlights.Ranges <- ranges
            highlights.Current <- current
            highlights.Viewport <- viewport ()
            highlights.InvalidateVisual()

    // Scroll so that the current match is in the top third of the view.
    let reveal () =
        match scroller (), textView viewer with
        | null, _
        | _, null -> ()
        | s, scope when current >= 0 && current < ranges.Length ->
            let r = bounds ranges[current]

            if not r.IsEmpty && scope.IsDescendantOf s then
                let r = scope.TransformToAncestor(s).TransformBounds r

                if r.Top < 0.0 || r.Bottom > s.ViewportHeight then
                    s.ScrollToVerticalOffset(s.VerticalOffset + r.Top - s.ViewportHeight / 3.0)
        | _ -> ()

    // The first match that the view shows, or the first after it; the first one when none is.
    let firstInView () =
        let view = viewport ()
        let scope = textView viewer

        if isNull scope || view.IsEmpty then
            0
        else
            let transform = scope.TransformToAncestor viewer

            ranges
            |> Array.tryFindIndex (fun range ->
                let r = bounds range
                not r.IsEmpty && (transform.TransformBounds r).Bottom >= view.Top)
            |> Option.defaultValue 0

    // Find again (the transcript changes), and keep the current match where it was.
    let search (keepAt: TextPointer) =
        let ix = index viewer.Document

        ranges <-
            TextSearch.matches limit query ix.text
            |> Array.choose (fun start ->
                let s = pointerAt ix start false
                let e = pointerAt ix (start + query.Length) true
                if isNull s || isNull e then None else Some(s, e))

        current <-
            if ranges.Length = 0 then -1
            elif isNull keepAt then firstInView ()
            else
                match ranges |> Array.tryFindIndex (fun (s, _) -> s.CompareTo keepAt >= 0) with
                | Some i -> i
                | None -> 0

    let currentStart () = if current >= 0 && current < ranges.Length then fst ranges[current] else null

    let changed = Event<unit>()

    member _.Query = query

    /// Where the current match is: "3 of 12", "No results"; empty without a query.
    member _.Status = if String.IsNullOrEmpty query then "" else TextSearch.status ranges.Length current limit

    member _.Changed = changed.Publish

    /// Find `text` from the start of the current match (as you type more), or from the view.
    member _.Search(text: string) =
        let keepAt = currentStart ()
        query <- text
        search keepAt
        reveal ()
        redraw ()
        changed.Trigger()

    /// Go to the next or the previous match.
    member _.Move(forward: bool) =
        if not (String.IsNullOrEmpty query) then
            search (currentStart ())
            current <- TextSearch.step ranges.Length current forward
            reveal ()
            redraw ()
            changed.Trigger()

    /// Draw the highlights again (after a scroll or a change of size).
    member _.Redraw() =
        if ranges.Length > 0 then
            redraw ()

    member _.Clear() =
        query <- ""
        ranges <- [||]
        current <- -1
        redraw ()
        changed.Trigger()
