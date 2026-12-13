/// Squiggles in the input box: the errors and warnings of the session's check of the input
/// (Ui/InputEditor.fs sets them).
namespace FSharp.Interactive.Editor

open System
open System.Collections.Generic
open System.ComponentModel.Composition

open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Adornments
open Microsoft.VisualStudio.Text.Tagging
open Microsoft.VisualStudio.Utilities

[<Sealed>]
type InputErrorTagger(buffer: ITextBuffer) =
    let changed = Event<EventHandler<SnapshotSpanEventArgs>, SnapshotSpanEventArgs>()
    let mutable tags: (ITrackingSpan * ErrorTag) list = []

    static member For(buffer: ITextBuffer) =
        buffer.Properties.GetOrCreateSingletonProperty(typeof<InputErrorTagger>, fun () -> InputErrorTagger buffer)

    /// Replaces the squiggles: (start, end, is an error, tooltip) in the snapshot.
    member this.Set(snapshot: ITextSnapshot, items: (int * int * bool * string) list) =
        let had = not tags.IsEmpty

        tags <-
            [ for start, finish, isError, tip in items do
                  if start >= 0 && finish <= snapshot.Length && finish > start then
                      let kind = if isError then PredefinedErrorTypeNames.SyntaxError else PredefinedErrorTypeNames.Warning
                      snapshot.CreateTrackingSpan(Span.FromBounds(start, finish), SpanTrackingMode.EdgeInclusive), ErrorTag(kind, tip) ]

        if had || not tags.IsEmpty then
            let current = buffer.CurrentSnapshot
            changed.Trigger(this, SnapshotSpanEventArgs(SnapshotSpan(current, 0, current.Length)))

    member this.Clear() = this.Set(buffer.CurrentSnapshot, [])

    interface ITagger<IErrorTag> with
        [<CLIEvent>]
        member _.TagsChanged = changed.Publish

        member _.GetTags(spans: NormalizedSnapshotSpanCollection) : IEnumerable<ITagSpan<IErrorTag>> =
            if spans.Count = 0 || tags.IsEmpty then
                Seq.empty
            else
                let snapshot = spans[0].Snapshot

                [ for tracking, tag in tags do
                      let span = tracking.GetSpan snapshot

                      if span.Length > 0 && spans.IntersectsWith(NormalizedSnapshotSpanCollection span) then
                          TagSpan<IErrorTag>(span, tag) :> ITagSpan<IErrorTag> ]
                :> IEnumerable<_>

[<Export(typeof<ITaggerProvider>)>]
[<ContentType(ContentTypes.Input)>]
[<TagType(typeof<IErrorTag>)>]
type internal InputErrorTaggerProvider() =
    interface ITaggerProvider with
        member _.CreateTagger<'T when 'T :> ITag>(buffer: ITextBuffer) : ITagger<'T> =
            box (InputErrorTagger.For buffer) :?> ITagger<'T>
