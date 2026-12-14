/// Completion and Quick Info in the input box. The session's own compiler answers: it knows
/// everything the session declared, referenced and opened.
namespace FSharp.Interactive.Editor

open System
open System.Collections.Generic
open System.Collections.Immutable
open System.ComponentModel.Composition
open System.Threading
open System.Threading.Tasks

open Microsoft.VisualStudio.Core.Imaging
open Microsoft.VisualStudio.Imaging
open Microsoft.VisualStudio.Imaging.Interop
open Microsoft.VisualStudio.Language.Intellisense
open Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion
open Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data
open Microsoft.VisualStudio.Language.StandardClassification
open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Adornments
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.Utilities

open FSharp.Interactive
open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic

module internal Rich =
    let private classification (kind: Lexer.TokenKind) =
        match kind with
        | Lexer.TokenKind.Keyword -> PredefinedClassificationTypeNames.Keyword
        | Lexer.TokenKind.String -> PredefinedClassificationTypeNames.String
        | Lexer.TokenKind.Comment -> PredefinedClassificationTypeNames.Comment
        | Lexer.TokenKind.Number -> PredefinedClassificationTypeNames.Number
        | Lexer.TokenKind.Operator
        | Lexer.TokenKind.Punctuation -> PredefinedClassificationTypeNames.Operator
        | Lexer.TokenKind.Preprocessor -> PredefinedClassificationTypeNames.PreprocessorKeyword
        | _ -> PredefinedClassificationTypeNames.Identifier

    /// F# code as classified runs, for tooltips.
    let code (text: string) =
        let runs = List<ClassifiedTextRun>()
        let mutable position = 0

        for t in Lexer.tokenize text do
            if t.Start > position then
                runs.Add(ClassifiedTextRun(PredefinedClassificationTypeNames.WhiteSpace, text.Substring(position, t.Start - position)))

            runs.Add(ClassifiedTextRun(classification t.Kind, text.Substring(t.Start, t.Length)))
            position <- t.End

        if position < text.Length then
            runs.Add(ClassifiedTextRun(PredefinedClassificationTypeNames.WhiteSpace, text.Substring position))

        ClassifiedTextElement(runs)

    let tip (info: QuickInfoResult) : obj =
        let parts = List<obj>()

        for line in info.signature.Replace("\r\n", "\n").Split('\n') do
            parts.Add(code line)

        if not (String.IsNullOrWhiteSpace info.documentation) then
            parts.Add(ClassifiedTextElement(ClassifiedTextRun(PredefinedClassificationTypeNames.NaturalLanguage, info.documentation.Trim())))

        ContainerElement(ContainerElementStyle.Stacked, parts) :> obj

module internal Connection =
    /// The key of the session in the properties of an input box's buffer.
    [<Literal>]
    let SessionKey = "FSharpInteractive.Session"

    /// The connection of the session of the input box with the buffer.
    let current (buffer: ITextBuffer) =
        match buffer.Properties.TryGetProperty<SessionManager> SessionKey with
        | true, session when not (isNull session) -> session.Connection
        | _ -> None

    let position (point: SnapshotPoint) =
        let snapshot = point.Snapshot
        let line = snapshot.GetLineFromPosition point.Position
        { code = snapshot.GetText(); line = line.LineNumber; column = point.Position - line.Start.Position }

type internal CompletionSource() as this =
    static let icons = Dictionary<string, ImageElement>()

    static let icon (kind: string) =
        match icons.TryGetValue kind with
        | true, i -> i
        | _ ->
            let moniker: ImageMoniker =
                match kind with
                | "method" -> KnownMonikers.MethodPublic
                | "property" -> KnownMonikers.PropertyPublic
                | "field" -> KnownMonikers.FieldPublic
                | "event" -> KnownMonikers.EventPublic
                | "interface" -> KnownMonikers.InterfacePublic
                | "struct" -> KnownMonikers.StructurePublic
                | "enum" -> KnownMonikers.EnumerationPublic
                | "enumMember"
                | "unionCase" -> KnownMonikers.EnumerationItemPublic
                | "union" -> KnownMonikers.UnionPublic
                | "exception" -> KnownMonikers.ExceptionPublic
                | "delegate" -> KnownMonikers.DelegatePublic
                | "module" -> KnownMonikers.ModulePublic
                | "namespace" -> KnownMonikers.NamespacePublic
                | "keyword" -> KnownMonikers.IntellisenseKeyword
                | "variable" -> KnownMonikers.LocalVariable
                | "constant" -> KnownMonikers.ConstantPublic
                | "operator" -> KnownMonikers.Operator
                | "typeParameter" -> KnownMonikers.Type
                | "type"
                | "record" -> KnownMonikers.ClassPublic
                | _ -> KnownMonikers.FieldPublic

            let i = ImageElement(ImageId(moniker.Guid, moniker.Id))
            icons[kind] <- i
            i

    /// The identifier (or #directive) that ends at `position`.
    static let wordStart (snapshot: ITextSnapshot) (position: int) =
        let mutable start = position

        while start > 0 && Lexer.isIdentifierChar (snapshot[start - 1]) do
            start <- start - 1

        if start > 0 && snapshot[start - 1] = '#' then start - 1 else start

    /// No completion inside strings and comments.
    static let inCode (point: SnapshotPoint) =
        let before = point.Snapshot.GetText(0, point.Position)
        let struct (tokens, unclosed) = Lexer.tokenizeWithState before

        unclosed = Lexer.Unclosed.Nothing
        && not (tokens.Length > 0
                && (let last = tokens[tokens.Length - 1]
                    last.End = before.Length && (last.Kind = Lexer.TokenKind.Comment || (last.Kind = Lexer.TokenKind.String && not (before.EndsWith "\"\"" && last.Length = 2)))))

    interface IAsyncCompletionSource with
        member _.InitializeCompletion(trigger: CompletionTrigger, triggerLocation: SnapshotPoint, _token: CancellationToken) =
            let c = trigger.Character

            let participates =
                match trigger.Reason with
                | CompletionTriggerReason.Insertion -> Char.IsLetter c || c = '_' || c = '.' || c = '#'
                | CompletionTriggerReason.Invoke
                | CompletionTriggerReason.InvokeAndCommitIfUnique -> true
                | CompletionTriggerReason.Backspace
                | CompletionTriggerReason.Deletion -> false
                | _ -> false

            if not participates || not (inCode triggerLocation) || (Connection.current triggerLocation.Snapshot.TextBuffer).IsNone then
                CompletionStartData.DoesNotParticipateInCompletion
            else
                let start = wordStart triggerLocation.Snapshot triggerLocation.Position
                CompletionStartData(CompletionParticipation.ProvidesItems, SnapshotSpan(triggerLocation.Snapshot, start, triggerLocation.Position - start))

        member _.GetCompletionContextAsync(_session, _trigger, triggerLocation, _applicableToSpan, token) =
            task {
                match Connection.current triggerLocation.Snapshot.TextBuffer with
                | None -> return CompletionContext.Empty
                | Some connection ->
                    try
                        let! list = connection.Complete(Connection.position triggerLocation, token)

                        if isNull (box list) || isNull list.items then
                            return CompletionContext.Empty
                        else
                            let items =
                                list.items
                                |> Array.map (fun item ->
                                    let insert = if String.IsNullOrEmpty item.insertText then item.label else item.insertText

                                    let completion =
                                        Data.CompletionItem(
                                            item.label,
                                            this,
                                            icon item.kind,
                                            ImmutableArray<CompletionFilter>.Empty,
                                            "",
                                            insert,
                                            item.label,
                                            item.label,
                                            ImmutableArray<ImageElement>.Empty
                                        )

                                    completion.Properties.AddProperty("fsi", struct (list.listId, item.index))
                                    completion)

                            return CompletionContext(ImmutableArray.CreateRange items)
                    with e ->
                        if not (e :? OperationCanceledException) then
                            Log.exn "completion" e

                        return CompletionContext.Empty
            }

        member _.GetDescriptionAsync(session, item, token) =
            task {
                match Connection.current session.TextView.TextBuffer, item.Properties.TryGetProperty<struct (int * int)> "fsi" with
                | Some connection, (true, struct (listId, index)) ->
                    try
                        let! info = connection.CompletionDetail({ listId = listId; index = index }, token)

                        if isNull (box info) || String.IsNullOrWhiteSpace info.signature then
                            return null
                        else
                            return Rich.tip info
                    with e ->
                        if not (e :? OperationCanceledException) then
                            Log.exn "completion detail" e

                        return null
                | _ -> return null
            }

[<Export(typeof<IAsyncCompletionSourceProvider>)>]
[<Name("F# Interactive input completion")>]
[<ContentType(ContentTypes.Input)>]
type internal CompletionSourceProvider() =
    interface IAsyncCompletionSourceProvider with
        member _.GetOrCreate(textView: ITextView) =
            textView.Properties.GetOrCreateSingletonProperty(fun () -> CompletionSource()) :> IAsyncCompletionSource

type internal CommitManager() =
    static let characters = [| '('; '.'; '['; '<' |]

    interface IAsyncCompletionCommitManager with
        member _.PotentialCommitCharacters = characters :> IEnumerable<char>
        member _.ShouldCommitCompletion(_session, _location, _typedChar, _token) = true
        member _.TryCommit(_session, _buffer, _item, _typedChar, _token) = CommitResult.Unhandled

[<Export(typeof<IAsyncCompletionCommitManagerProvider>)>]
[<Name("F# Interactive input commit")>]
[<ContentType(ContentTypes.Input)>]
type internal CommitManagerProvider() =
    interface IAsyncCompletionCommitManagerProvider with
        member _.GetOrCreate(textView: ITextView) =
            textView.Properties.GetOrCreateSingletonProperty(fun () -> CommitManager()) :> IAsyncCompletionCommitManager

type internal QuickInfoSource(buffer: ITextBuffer) =
    interface IAsyncQuickInfoSource with
        member _.GetQuickInfoItemAsync(session: IAsyncQuickInfoSession, token: CancellationToken) =
            task {
                let point = session.GetTriggerPoint(buffer.CurrentSnapshot)

                match Connection.current buffer with
                | Some connection when point.HasValue ->
                    try
                        let point = point.Value
                        let! info = connection.QuickInfo(Connection.position point, token)

                        if isNull (box info) || String.IsNullOrWhiteSpace info.signature then
                            return null
                        else
                            let line = point.GetContainingLine()
                            let start = min line.End.Position (line.Start.Position + info.startColumn)
                            let finish = min line.End.Position (max start (line.Start.Position + info.endColumn))
                            let span = point.Snapshot.CreateTrackingSpan(Span.FromBounds(start, finish), SpanTrackingMode.EdgeInclusive)
                            return QuickInfoItem(span, Rich.tip info)
                    with e ->
                        if not (e :? OperationCanceledException) then
                            Log.exn "quick info" e

                        return null
                | _ -> return null
            }

        member _.Dispose() = ()

[<Export(typeof<IAsyncQuickInfoSourceProvider>)>]
[<Name("F# Interactive input Quick Info")>]
[<ContentType(ContentTypes.Input)>]
[<Order>]
type internal QuickInfoSourceProvider() =
    interface IAsyncQuickInfoSourceProvider with
        member _.TryCreateQuickInfoSource(buffer: ITextBuffer) = new QuickInfoSource(buffer) :> IAsyncQuickInfoSource
