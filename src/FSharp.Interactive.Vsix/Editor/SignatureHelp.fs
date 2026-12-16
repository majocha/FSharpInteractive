/// Signature help in the input box: the parameters of the method or function whose arguments the
/// caret is in. The session's compiler answers (`fsi/signatureHelp`), so it knows the functions of
/// the session too. The answer comes asynchronously, and the editor's signature help source is
/// synchronous: `request` keeps the answer on the view and then starts or updates the session,
/// and the source reads the answer from there.
namespace FSharp.Interactive.Editor

open System
open System.Collections.Generic
open System.Collections.ObjectModel
open System.ComponentModel.Composition
open System.Threading
open System.Threading.Tasks

open Microsoft.VisualStudio.Language.Intellisense
open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.Utilities

open FSharp.Interactive
open FSharp.Interactive.Protocol

type internal SignatureParameter(signature: ISignature, name: string, locus: Span) =
    interface IParameter with
        member _.Documentation = ""
        member _.Locus = locus
        member _.Name = name
        member _.PrettyPrintedLocus = locus
        member _.Signature = signature

type internal Signature(span: ITrackingSpan, item: SignatureItem, active: int) as this =
    let changed = Event<EventHandler<CurrentParameterChangedEventArgs>, CurrentParameterChangedEventArgs>()

    // Lazy: the parameters refer to the signature, which is not ready in the constructor.
    let parameters =
        lazy
            (item.parameters
             |> Array.map (fun p -> SignatureParameter(this, p.name, Span(p.start, p.length)) :> IParameter)
             |> ReadOnlyCollection)

    interface ISignature with
        member _.ApplicableToSpan = span
        member _.Content = item.label
        member _.PrettyPrintedContent = item.label
        member _.Documentation = item.documentation
        member _.Parameters = parameters.Value

        member _.CurrentParameter =
            let all = parameters.Value
            if active >= 0 && active < all.Count then all[active] else null

        [<CLIEvent>]
        member _.CurrentParameterChanged = changed.Publish

/// The last answer of the session for a view, and the request that runs.
type internal SignatureHelpState() =
    member val Result: SignatureHelpResult = Unchecked.defaultof<_> with get, set
    member val Snapshot: ITextSnapshot = null with get, set
    member val Running: CancellationTokenSource = null with get, set

    static member Of(view: ITextView) =
        view.Properties.GetOrCreateSingletonProperty(fun () -> SignatureHelpState())

type internal SignatureHelpSource() =
    interface ISignatureHelpSource with
        member _.AugmentSignatureHelpSession(session: ISignatureHelpSession, signatures: IList<ISignature>) =
            let state = SignatureHelpState.Of session.TextView
            let result = state.Result
            let snapshot = state.Snapshot

            if not (isNull (box result)) && not (isNull snapshot) && result.line < snapshot.LineCount then
                let line = snapshot.GetLineFromLineNumber result.line
                let start = min line.End.Position (line.Start.Position + result.column)
                let caret = session.TextView.Caret.Position.BufferPosition.TranslateTo(snapshot, PointTrackingMode.Positive).Position
                // EdgeInclusive: the span grows with the arguments that the user types.
                let span = snapshot.CreateTrackingSpan(Span.FromBounds(start, max start caret), SpanTrackingMode.EdgeInclusive)

                for item in result.signatures do
                    signatures.Add(Signature(span, item, result.activeParameter))

        member _.GetBestMatch(session: ISignatureHelpSession) =
            let result = (SignatureHelpState.Of session.TextView).Result

            if isNull (box result) || result.activeSignature >= session.Signatures.Count then
                null
            else
                session.Signatures[result.activeSignature]

        member _.Dispose() = ()

[<Export(typeof<ISignatureHelpSourceProvider>)>]
[<Name("F# Interactive input signature help")>]
[<ContentType(ContentTypes.Input)>]
[<Order>]
type internal SignatureHelpSourceProvider() =
    interface ISignatureHelpSourceProvider with
        member _.TryCreateSignatureHelpSource(_buffer: ITextBuffer) = new SignatureHelpSource() :> ISignatureHelpSource

module internal SignatureHelp =

    /// The characters after which the input box asks for signature help: they start or end an
    /// argument.
    let isTrigger (text: string) =
        text = "(" || text = "()" || text = "," || text = " " || text = ")"

    /// Asks the session for the signatures at the caret. Then it starts the signature help, updates
    /// it, or closes it when the caret is not in arguments.
    let request (broker: ISignatureHelpBroker) (view: ITextView) =
        let state = SignatureHelpState.Of view

        if not (isNull state.Running) then
            state.Running.Cancel()
            state.Running <- null

        match Connection.current view.TextBuffer with
        | None -> ()
        | Some connection ->
            let caret = view.Caret.Position.BufferPosition
            let snapshot = caret.Snapshot
            let cancel = new CancellationTokenSource()
            state.Running <- cancel

            connection
                .SignatureHelp(Connection.position caret, cancel.Token)
                .ContinueWith(
                    (fun (t: Task<SignatureHelpResult>) ->
                        // Only for the text that was asked about: a newer request comes for newer text.
                        if not cancel.IsCancellationRequested && not view.IsClosed && obj.ReferenceEquals(view.TextSnapshot, snapshot) then
                            let result = if t.Status = TaskStatus.RanToCompletion then t.Result else Unchecked.defaultof<_>

                            if t.IsFaulted then
                                Log.write ("signature help: " + t.Exception.InnerException.Message)

                            if isNull (box result) || isNull result.signatures || result.signatures.Length = 0 then
                                broker.DismissAllSessions view
                            else
                                state.Result <- result
                                state.Snapshot <- snapshot

                                match broker.GetSessions view with
                                | sessions when sessions.Count > 0 ->
                                    for session in sessions do
                                        session.Recalculate()
                                | _ -> broker.TriggerSignatureHelp view |> ignore),
                    TaskScheduler.FromCurrentSynchronizationContext()
                )
            |> ignore

    /// Shows the next or the previous overload. False when there is only one.
    let selectOther (broker: ISignatureHelpBroker) (view: ITextView) (step: int) =
        match broker.GetSessions view |> Seq.tryHead with
        | Some session when session.Signatures.Count > 1 ->
            let count = session.Signatures.Count
            let index = max 0 (session.Signatures.IndexOf session.SelectedSignature)
            session.SelectedSignature <- session.Signatures[(index + step + count) % count]
            true
        | _ -> false
