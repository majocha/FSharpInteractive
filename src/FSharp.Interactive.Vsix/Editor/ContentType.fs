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

/// Colors for the input box: the editor's own keyword, string, comment... classifications.
type internal InputClassifier(buffer: ITextBuffer, standard: IStandardClassificationService) =
    let changed = Event<EventHandler<ClassificationChangedEventArgs>, ClassificationChangedEventArgs>()
    let mutable cache: (ITextSnapshot * Lexer.Token[]) option = None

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

    do
        // A change can turn the rest of the text into a string or a comment: classify it all again.
        buffer.Changed.Add(fun e ->
            let snapshot = e.After
            changed.Trigger(null, ClassificationChangedEventArgs(SnapshotSpan(snapshot, 0, snapshot.Length))))

    interface IClassifier with
        [<CLIEvent>]
        member _.ClassificationChanged = changed.Publish

        member _.GetClassificationSpans(span: SnapshotSpan) : IList<ClassificationSpan> =
            let result = List<ClassificationSpan>()

            for t in tokens span.Snapshot do
                if t.End > span.Start.Position && t.Start < span.End.Position && t.End <= span.Snapshot.Length then
                    result.Add(ClassificationSpan(SnapshotSpan(span.Snapshot, t.Start, t.Length), classification t.Kind))

            result :> IList<_>

[<Export(typeof<IClassifierProvider>)>]
[<ContentType(ContentTypes.Input)>]
type internal InputClassifierProvider [<ImportingConstructor>] (standard: IStandardClassificationService) =
    interface IClassifierProvider with
        member _.GetClassifier(buffer: ITextBuffer) =
            buffer.Properties.GetOrCreateSingletonProperty(fun () -> InputClassifier(buffer, standard)) :> IClassifier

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
