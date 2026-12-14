/// The links from cells to their code ("Demo.fsx:4–6") follow the edits of an open file: an edit
/// above the code moves the lines of its Origin. The window shows the new lines, and a run again
/// uses them.
module FSharp.Interactive.Editor.SourceLinks

open System.Collections.Generic

open Microsoft.VisualStudio.Text

open FSharp.Interactive

/// A buffer keeps the links of this many sends at most: the oldest go first.
let private most = 500

/// The links of one buffer. The buffer keeps them in its properties, so they go when the buffer
/// goes. The origins do not keep the buffer.
type private Links(buffer: ITextBuffer) =
    let links = List<struct (ITrackingSpan * Origin)>()

    let lines (snapshot: ITextSnapshot) (span: ITrackingSpan) =
        let s = span.GetSpan snapshot
        let first = snapshot.GetLineNumberFromPosition s.Start.Position
        let last = snapshot.GetLineNumberFromPosition(max s.Start.Position (s.End.Position - (if s.Length > 0 then 1 else 0)))
        first + 1, last + 1

    do
        buffer.Changed.Add(fun e ->
            for struct (span, origin) in links do
                origin.MoveTo(lines e.After span))

    member _.Add(span: SnapshotSpan, origin: Origin) =
        // One send, one link: the same origin again (a second Add) moves its span.
        links.RemoveAll(fun struct (_, o) -> obj.ReferenceEquals(o, origin)) |> ignore
        links.Add(struct (span.Snapshot.CreateTrackingSpan(span.Span, SpanTrackingMode.EdgeExclusive), origin))

        if links.Count > most then
            links.RemoveRange(0, links.Count - most)

/// `origin` is the link to `span`: its lines follow the edits of the buffer from now on.
let track (span: SnapshotSpan) (origin: Origin) =
    if not (isNull origin) then
        let buffer = span.Snapshot.TextBuffer
        let links = buffer.Properties.GetOrCreateSingletonProperty(typeof<Links>, fun () -> Links(buffer))
        links.Add(span, origin)
