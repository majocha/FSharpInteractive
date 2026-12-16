/// The input box's content type, its colors and its indentation.
namespace FSharp.Interactive.Editor

open System
open System.Collections.Generic
open System.ComponentModel.Composition

open Microsoft.VisualStudio.Language.StandardClassification
open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Classification
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.Utilities

open FSharp.Interactive.Logic

module ContentTypes =
    [<Literal>]
    let Input = "FSharpInteractive"

    /// The role of the input box's text view.
    [<Literal>]
    let InputRole = "FSharpInteractiveInput"

    /// The F# editor's content type (FSharp.Editor).
    [<Literal>]
    let FSharp = "F#"

module internal Definitions =
    [<Export>]
    [<Name(ContentTypes.Input)>]
    [<BaseDefinition("code")>]
    let InputContentType: ContentTypeDefinition = null

/// The compiler's colors of the names in the input box, from the session's check of the input
/// (Ui/InputEditor.fs sets them). They follow the edits until the next check. A name whose text
/// changed loses its color: it can be another name now.
[<Sealed>]
type InputNames(buffer: ITextBuffer) =
    let changed = Event<unit>()
    let mutable names: (ITrackingSpan * string * string) list = []

    static member For(buffer: ITextBuffer) =
        buffer.Properties.GetOrCreateSingletonProperty(typeof<InputNames>, fun () -> InputNames buffer)

    /// Replaces the names: (start, end, compiler kind) in the snapshot, in order, without overlaps.
    member _.Set(snapshot: ITextSnapshot, items: struct (int * int * string)[]) =
        let had = not names.IsEmpty

        names <-
            [ for struct (start, finish, kind) in items do
                  if start >= 0 && finish <= snapshot.Length && finish > start then
                      let span = Span.FromBounds(start, finish)
                      snapshot.CreateTrackingSpan(span, SpanTrackingMode.EdgeExclusive), snapshot.GetText span, kind ]

        if had || not names.IsEmpty then
            changed.Trigger()

    member this.Clear() = this.Set(buffer.CurrentSnapshot, [||])

    member _.Changed = changed.Publish

    /// The names in this snapshot as (start, end, kind), in order.
    member _.In(snapshot: ITextSnapshot) : struct (int * int * string)[] =
        [|
            for tracking, text, kind in names do
                let span = tracking.GetSpan snapshot

                if span.Length = text.Length && span.GetText() = text then
                    struct (span.Start.Position, span.End.Position, kind)
        |]

/// Colors for the input box: the editor's own keyword, string, comment... classifications, and the
/// compiler's colors of names over them (Logic/Coloring.fs), as in the transcript.
type internal InputClassifier(buffer: ITextBuffer, standard: IStandardClassificationService, registry: IClassificationTypeRegistryService) =
    let changed = Event<EventHandler<ClassificationChangedEventArgs>, ClassificationChangedEventArgs>()
    let mutable cache: (ITextSnapshot * Lexer.Token[]) option = None
    let mutable partsCache: (ITextSnapshot * Coloring.Part[]) option = None
    let names = InputNames.For buffer
    let kinds = Dictionary<string, IClassificationType>()

    /// The first classification of a compiler kind that Visual Studio has; null for none.
    let kindClassification (kind: string) =
        match kinds.TryGetValue kind with
        | true, c -> c
        | _ ->
            let c =
                Coloring.classifications kind
                |> List.tryPick (fun name -> match registry.GetClassificationType name with null -> None | c -> Some c)
                |> Option.toObj

            kinds[kind] <- c
            c

    let classification (kind: Lexer.TokenKind) =
        match kind with
        | Lexer.TokenKind.Keyword -> standard.Keyword
        | Lexer.TokenKind.String -> standard.StringLiteral
        | Lexer.TokenKind.Comment -> standard.Comment
        | Lexer.TokenKind.Number -> standard.NumberLiteral
        | Lexer.TokenKind.Operator -> standard.Operator
        | Lexer.TokenKind.Preprocessor -> standard.PreprocessorKeyword
        | Lexer.TokenKind.TypeVariable -> standard.SymbolReference
        | Lexer.TokenKind.Punctuation -> standard.Operator
        | _ -> standard.Identifier

    let tokens (snapshot: ITextSnapshot) =
        match cache with
        | Some(s, t) when obj.ReferenceEquals(s, snapshot) -> t
        | _ ->
            let t = Lexer.tokenize (snapshot.GetText())
            cache <- Some(snapshot, t)
            t

    let parts (snapshot: ITextSnapshot) =
        match partsCache with
        | Some(s, p) when obj.ReferenceEquals(s, snapshot) -> p
        | _ ->
            let p = Coloring.partsOf snapshot.Length (tokens snapshot) (names.In snapshot)
            partsCache <- Some(snapshot, p)
            p

    let all () =
        let snapshot = buffer.CurrentSnapshot
        changed.Trigger(null, ClassificationChangedEventArgs(SnapshotSpan(snapshot, 0, snapshot.Length)))

    do
        // A change can turn the rest of the text into a string or a comment: classify it all again.
        buffer.Changed.Add(fun _ -> all ())

        names.Changed.Add(fun () ->
            partsCache <- None
            all ())

    interface IClassifier with
        [<CLIEvent>]
        member _.ClassificationChanged = changed.Publish

        member _.GetClassificationSpans(span: SnapshotSpan) : IList<ClassificationSpan> =
            let result = List<ClassificationSpan>()

            for p in parts span.Snapshot do
                let finish = p.Start + p.Length

                if finish > span.Start.Position && p.Start < span.End.Position && finish <= span.Snapshot.Length then
                    let c =
                        match (if isNull p.Kind then null else kindClassification p.Kind) with
                        | null -> classification p.Token
                        | c -> c

                    result.Add(ClassificationSpan(SnapshotSpan(span.Snapshot, p.Start, p.Length), c))

            result :> IList<_>

[<Export(typeof<IClassifierProvider>)>]
[<ContentType(ContentTypes.Input)>]
type internal InputClassifierProvider
    [<ImportingConstructor>]
    (standard: IStandardClassificationService, registry: IClassificationTypeRegistryService) =
    interface IClassifierProvider with
        member _.GetClassifier(buffer: ITextBuffer) =
            buffer.Properties.GetOrCreateSingletonProperty(fun () -> InputClassifier(buffer, standard, registry)) :> IClassifier

/// Enter in the input box indents the new line like the line before it, deeper after `=`, `->`,
/// `then`, an open bracket.
type internal InputSmartIndent(view: ITextView) =
    interface ISmartIndent with
        member _.GetDesiredIndentation(line: ITextSnapshotLine) =
            if line.LineNumber = 0 then
                Nullable 0
            else
                let previous = line.Snapshot.GetLineFromLineNumber(line.LineNumber - 1)
                Nullable(Submission.indentAfter (previous.GetText()))

        member _.Dispose() = ()

[<Export(typeof<ISmartIndentProvider>)>]
[<ContentType(ContentTypes.Input)>]
type internal InputSmartIndentProvider() =
    interface ISmartIndentProvider with
        member _.CreateSmartIndent(view: ITextView) = new InputSmartIndent(view) :> ISmartIndent
