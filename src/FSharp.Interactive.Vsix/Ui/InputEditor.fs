/// The input box: a real Visual Studio editor (selection, undo, multi-caret, completion, Quick
/// Info) with REPL keys. By default (as in notebooks) Enter adds a line, Shift+Enter runs, and
/// Enter after a final `;;` runs. With "Enter runs complete input", Enter runs complete code and
/// Shift+Enter adds a line. Ctrl+Enter always runs, Up/Down at the first/last line go through
/// the history, Esc clears.
module FSharp.Interactive.Ui.InputEditor

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open System.Windows
open System.Windows.Controls
open System.Windows.Input
open System.Windows.Media
open System.Windows.Threading

open Microsoft.VisualStudio
open Microsoft.VisualStudio.ComponentModelHost
open Microsoft.VisualStudio.Editor
open Microsoft.VisualStudio.Language.Intellisense
open Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion
open Microsoft.VisualStudio.OLE.Interop
open Microsoft.VisualStudio.Shell
open Microsoft.VisualStudio.Text
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.TextManager.Interop
open Microsoft.VisualStudio.Utilities

open FSharp.Interactive
open FSharp.Interactive.Editor
open FSharp.Interactive.Logic
open FSharp.Interactive.Logic.History

let historyPath = Path.Combine(Log.dataFolder, "history.txt")

/// The key that runs the input, for texts.
let runKey () = if Settings.current.EnterRuns then "Enter" else "Shift+Enter"

/// The text in the empty input box.
let placeholderText () =
    if Settings.current.EnterRuns then "F# code — Enter runs it, Shift+Enter adds a line"
    else "F# code — Shift+Enter runs it, or end it with ;; and press Enter"

/// The line of key hints under the input box.
let hintText () =
    if Settings.current.EnterRuns then
        "Enter run · Shift+Enter new line · Ctrl+Enter run anyway · ↑↓ history · Esc clear"
    else
        "Shift+Enter run · Enter new line · ;; Enter run · ↑↓ history · Esc clear"

/// The most lines the box grows to by itself, until the window says how many fit (AvailableLines).
let private defaultMaxLines = 14

type private Filter(handler: Guid -> uint32 -> bool) =
    member val Next: IOleCommandTarget = null with get, set

    interface IOleCommandTarget with
        member this.QueryStatus(pguidCmdGroup: byref<Guid>, cCmds: uint32, prgCmds: OLECMD[], pCmdText: nativeint) =
            this.Next.QueryStatus(&pguidCmdGroup, cCmds, prgCmds, pCmdText)

        member this.Exec(pguidCmdGroup: byref<Guid>, nCmdID: uint32, nCmdexecopt: uint32, pvaIn: nativeint, pvaOut: nativeint) =
            if handler pguidCmdGroup nCmdID then
                VSConstants.S_OK
            else
                this.Next.Exec(&pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut)

[<AllowNullLiteral>]
type InputEditor(session: SessionManager, onSubmit: string -> unit) =
    let componentModel = Package.GetGlobalService(typeof<SComponentModel>) :?> IComponentModel
    let adapters = componentModel.GetService<IVsEditorAdaptersFactoryService>()
    let factory = componentModel.GetService<ITextEditorFactoryService>()
    let contentTypes = componentModel.GetService<IContentTypeRegistryService>()
    let completion = componentModel.GetService<IAsyncCompletionBroker>()
    let quickInfo = componentModel.GetService<IAsyncQuickInfoBroker>()
    let signatureHelp = componentModel.GetService<ISignatureHelpBroker>()
    let oleProvider = Package.GetGlobalService(typeof<Microsoft.VisualStudio.OLE.Interop.IServiceProvider>) :?> Microsoft.VisualStudio.OLE.Interop.IServiceProvider

    let history = History(500)
    do (try history.Load historyPath with e -> Log.exn "history" e)

    // All the windows share the file: read it again first, so that the entries of the other
    // windows stay.
    let remember (code: string) =
        try
            history.Load historyPath
        with e ->
            Log.exn "history" e

        history.Add code

        try
            history.Save historyPath
        with e ->
            Log.exn "history" e

    let bufferAdapter = adapters.CreateVsTextBufferAdapter(oleProvider, contentTypes.GetContentType ContentTypes.Input)
    do bufferAdapter.InitializeContent("", 0) |> ignore

    let roles =
        factory.CreateTextViewRoleSet(
            PredefinedTextViewRoles.Editable,
            PredefinedTextViewRoles.Interactive,
            PredefinedTextViewRoles.Analyzable,
            ContentTypes.InputRole
        )

    let viewAdapter = adapters.CreateVsTextViewAdapter(oleProvider, roles)

    do
        let flags =
            uint32 TextViewInitFlags.VIF_HSCROLL
            ||| uint32 TextViewInitFlags.VIF_VSCROLL
            ||| uint32 TextViewInitFlags2.VIF_SUPPRESSBORDER
            ||| uint32 TextViewInitFlags2.VIF_SUPPRESS_STATUS_BAR_UPDATE
            ||| uint32 TextViewInitFlags2.VIF_SUPPRESSTRACKCHANGES
            ||| uint32 TextViewInitFlags3.VIF_NO_HWND_SUPPORT

        let init = INITVIEW(fSelectionMargin = 0u, fWidgetMargin = 0u, fVirtualSpace = 0u, fDragDropMove = 1u)
        viewAdapter.Initialize(bufferAdapter :?> IVsTextLines, IntPtr.Zero, flags, [| init |]) |> ignore

    let host = adapters.GetWpfTextViewHost viewAdapter
    let view = host.TextView
    do view.TextBuffer.Properties[Connection.SessionKey] <- session

    do
        let options = view.Options

        let set (key: EditorOptionKey<'T>) (value: 'T) =
            try
                options.SetOptionValue(key, value)
            with _ ->
                ()

        let setNamed (name: string) (value: obj) =
            try
                if options.IsOptionDefined(name, false) then
                    options.SetOptionValue(name, value)
            with _ ->
                ()

        set DefaultTextViewHostOptions.LineNumberMarginId false
        set DefaultTextViewHostOptions.GlyphMarginId false
        set DefaultTextViewHostOptions.SelectionMarginId false
        set DefaultTextViewHostOptions.OutliningMarginId false
        set DefaultTextViewHostOptions.ChangeTrackingId false
        set DefaultTextViewHostOptions.ZoomControlId false
        set DefaultTextViewHostOptions.HorizontalScrollBarId false
        set DefaultTextViewHostOptions.ShowEnhancedScrollBarOptionId false
        set DefaultTextViewHostOptions.ShowScrollBarAnnotationsOptionId false
        setNamed "TextViewHost/FileHealthIndicator" false
        setNamed "TextViewHost/EditingState" false
        setNamed "TextViewHost/ShowNavigationBar" false
        set DefaultTextViewOptions.WordWrapStyleId (WordWrapStyles.WordWrap ||| WordWrapStyles.AutoIndent)
        set DefaultWpfViewOptions.EnableHighlightCurrentLineId false
        // The view gets the "output" category, which Fonts and Colors does not theme: keywords then
        // have the light theme's colors on a dark background. "text" is the code editor's category.
        set DefaultWpfViewOptions.AppearanceCategory "text"
        set DefaultOptions.ConvertTabsToSpacesOptionId true
        set DefaultOptions.IndentSizeOptionId 4
        set DefaultOptions.TabSizeOptionId 4

    let placeholder =
        TextBlock(
            Text = placeholderText (),
            IsHitTestVisible = false,
            Foreground = Palette.Dim,
            FontFamily = Palette.CodeFont,
            FontSize = Palette.CodeSize,
            Margin = Thickness(2.0, 1.0, 0.0, 0.0),
            VerticalAlignment = VerticalAlignment.Top
        )

    let root = Grid()
    do root.Children.Add host.HostControl |> ignore
    do root.Children.Add placeholder |> ignore

    let mutable settingText = false

    let text () = view.TextBuffer.CurrentSnapshot.GetText()

    let setText (value: string) (caretAtEnd: bool) =
        settingText <- true

        try
            let snapshot = view.TextBuffer.CurrentSnapshot
            use edit = view.TextBuffer.CreateEdit()
            edit.Replace(0, snapshot.Length, (if isNull value then "" else value)) |> ignore
            edit.Apply() |> ignore
            let snapshot = view.TextBuffer.CurrentSnapshot
            let position = if caretAtEnd then snapshot.Length else snapshot.GetLineFromLineNumber(0).End.Position
            view.Caret.MoveTo(SnapshotPoint(snapshot, position)) |> ignore
            view.Caret.EnsureVisible()
        finally
            settingText <- false

    // Lines that the user pinned by dragging the grip (0: the box follows the code), and the lines
    // that the box can grow to by itself (half of the window).
    let mutable pinnedLines = 0
    let mutable availableLines = defaultMaxLines
    let mutable scrollQueued = false

    // The first line is above the box, or only a part of it shows.
    let scrolledDown (lines: ITextViewLineCollection) =
        lines.FirstVisibleLine.Start.Position > 0 || lines.FirstVisibleLine.VisibilityState <> Formatting.VisibilityState.FullyVisible

    // When all the code fits, the first line is at the top. A box that grew after the caret moved
    // (text put in at once, or a pinned height) can keep an old scroll position: the code then
    // starts above the box. The editor does not allow a scroll during its layout, so after it.
    let showFromTop () =
        if not scrollQueued then
            scrollQueued <- true

            view.VisualElement.Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                Action(fun () ->
                    scrollQueued <- false

                    try
                        if not view.IsClosed && not view.InLayout then
                            let snapshot = view.TextSnapshot
                            let lines = view.TextViewLines

                            if not (isNull lines) && scrolledDown lines then
                                view.DisplayTextLineContainingBufferPosition(SnapshotPoint(snapshot, 0), 0.0, ViewRelativePosition.Top)
                    with e ->
                        Log.exn "input scroll" e)
            )
            |> ignore

    let updateHeight () =
        try
            let snapshot = view.TextSnapshot
            let lines = view.TextViewLines

            let visual =
                if not (isNull lines) && lines.FormattedSpan.Start.Position = 0 && lines.FormattedSpan.End.Position = snapshot.Length then
                    lines.Count
                else
                    snapshot.LineCount

            let wanted = max visual snapshot.LineCount
            // The code makes the box taller up to the cap; a pinned height stays even when the box is emptier.
            let cap = max pinnedLines availableLines
            let count = max 1 (max pinnedLines (min cap wanted))
            let lineHeight = if view.LineHeight > 0.0 then view.LineHeight else 16.0
            let height = float count * lineHeight + 6.0

            // Height starts as NaN, and a comparison with NaN is false.
            if Double.IsNaN host.HostControl.Height || abs (host.HostControl.Height - height) > 0.5 then
                host.HostControl.Height <- height

            // The scroll bar only when the input is taller than the box.
            let scroll = wanted > count

            if not scroll && not (isNull lines) && scrolledDown lines then
                showFromTop ()

            if view.Options.GetOptionValue DefaultTextViewHostOptions.VerticalScrollBarId <> scroll then
                view.Options.SetOptionValue(DefaultTextViewHostOptions.VerticalScrollBarId, scroll)

            placeholder.Visibility <- (if snapshot.Length = 0 then Visibility.Visible else Visibility.Collapsed)
        with e ->
            Log.exn "input height" e

    // The session checks the input as you type: squiggles, a summary for the line below, and the
    // compiler's colors of the names.
    let errors = InputErrorTagger.For view.TextBuffer
    let names = InputNames.For view.TextBuffer
    let errorsChanged = Event<string option>()
    let checkTimer = DispatcherTimer(Interval = TimeSpan.FromMilliseconds 500.0)
    let mutable checking: CancellationTokenSource = null
    let mutable summary: string option = None

    let report (value: string option) =
        if value <> summary then
            summary <- value
            errorsChanged.Trigger value

    let clearErrors () =
        errors.Clear()
        names.Clear()
        report None

    let check () =
        checkTimer.Stop()

        if not (isNull checking) then
            checking.Cancel()
            checking <- null

        let snapshot = view.TextBuffer.CurrentSnapshot
        let code = snapshot.GetText()

        match Connection.current view.TextBuffer with
        // Also unfinished input, for the colors: Checking.shown gives no errors for it.
        | Some conn when not (String.IsNullOrWhiteSpace code) ->
            let cancel = new CancellationTokenSource()
            checking <- cancel

            conn
                .Check({ FSharp.Interactive.Protocol.TextPosition.code = code; line = 0; column = 0 }, cancel.Token)
                .ContinueWith(
                    (fun (t: Task<FSharp.Interactive.Protocol.CheckResult>) ->
                        // Only for the text that was checked: a newer check comes for newer text.
                        if not cancel.IsCancellationRequested && obj.ReferenceEquals(view.TextBuffer.CurrentSnapshot, snapshot) then
                            if t.Status = TaskStatus.RanToCompletion then
                                let result = t.Result

                                names.Set(
                                    snapshot,
                                    if isNull result.colors then [||] else Coloring.offsets code result.colors
                                )

                                let shown = Checking.shown code result.diagnostics

                                errors.Set(
                                    snapshot,
                                    [ for d in shown do
                                          let struct (first, last) = Checking.span code d
                                          first, last, d.severity = FSharp.Interactive.Protocol.Severity.Error, Checking.describe d ]
                                )

                                report (Checking.summary shown)
                            elif t.IsFaulted then
                                Log.write ("check: " + t.Exception.InnerException.Message)),
                    TaskScheduler.FromCurrentSynchronizationContext()
                )
            |> ignore
        | _ -> clearErrors ()

    let caretLine () = view.Caret.Position.BufferPosition.GetContainingLine().LineNumber
    let isPopupOpen () =
        completion.IsCompletionActive view || quickInfo.IsQuickInfoActive view || signatureHelp.IsSignatureHelpActive view

    let submit (force: bool) =
        let code = Submission.stripDoubleSemicolon (text ())

        if not (String.IsNullOrWhiteSpace code) then
            remember code
            signatureHelp.DismissAllSessions view

            setText "" true
            onSubmit code
        elif force then
            setText "" true

    let escaped = Event<unit>()

    let onReturn () =
        let modifiers = Keyboard.Modifiers

        if completion.IsCompletionActive view then
            false
        elif modifiers.HasFlag ModifierKeys.Control then
            submit true
            true
        elif not Settings.current.EnterRuns then
            // The notebook style: Shift+Enter runs; Enter adds a line, except after a final ;;.
            if modifiers.HasFlag ModifierKeys.Shift then
                submit true
                true
            else
                let snapshot = view.TextSnapshot
                let caret = view.Caret.Position.BufferPosition.Position
                let before = snapshot.GetText(0, caret)
                let after = snapshot.GetText(caret, snapshot.Length - caret)

                if Submission.endsWithRun before after then
                    submit true
                    true
                else
                    false
        elif modifiers.HasFlag ModifierKeys.Shift then
            false
        else
            let snapshot = view.TextSnapshot
            let content = snapshot.GetText()

            if String.IsNullOrWhiteSpace content then
                true
            elif caretLine () = snapshot.LineCount - 1 && Submission.isComplete content then
                submit false
                true
            else
                false

    let handle (group: Guid) (id: uint32) =
        if group = VSConstants.VSStd2K then
            match enum<VSConstants.VSStd2KCmdID> (int id) with
            | VSConstants.VSStd2KCmdID.RETURN -> onReturn ()
            | VSConstants.VSStd2KCmdID.OPENLINEABOVE
            | VSConstants.VSStd2KCmdID.OPENLINEBELOW when not (completion.IsCompletionActive view) ->
                // Ctrl+Enter and Ctrl+Shift+Enter
                submit true
                true
            // Up and Down show the other overloads, Esc closes the signature help.
            | VSConstants.VSStd2KCmdID.UP when signatureHelp.IsSignatureHelpActive view && not (completion.IsCompletionActive view) ->
                SignatureHelp.selectOther signatureHelp view -1
            | VSConstants.VSStd2KCmdID.DOWN when signatureHelp.IsSignatureHelpActive view && not (completion.IsCompletionActive view) ->
                SignatureHelp.selectOther signatureHelp view 1
            | VSConstants.VSStd2KCmdID.CANCEL when signatureHelp.IsSignatureHelpActive view && not (completion.IsCompletionActive view) ->
                signatureHelp.DismissAllSessions view
                true
            | VSConstants.VSStd2KCmdID.UP when not (isPopupOpen ()) && caretLine () = 0 && view.Selection.IsEmpty ->
                match history.Previous(text ()) with
                | Some entry -> setText entry true
                | None -> ()

                true
            | VSConstants.VSStd2KCmdID.DOWN when not (isPopupOpen ()) && history.IsNavigating && caretLine () = view.TextSnapshot.LineCount - 1 && view.Selection.IsEmpty ->
                match history.Next() with
                | Some entry -> setText entry true
                | None -> ()

                true
            | VSConstants.VSStd2KCmdID.CANCEL when not (isPopupOpen ()) ->
                escaped.Trigger()

                if view.TextSnapshot.Length > 0 then
                    history.StopNavigating()
                    setText "" true
                    true
                else
                    false
            | _ -> false
        else
            false

    let filter = Filter(handle)

    do
        let mutable next = null
        viewAdapter.AddCommandFilter(filter, &next) |> ignore
        filter.Next <- next

        view.TextBuffer.Changed.Add(fun e ->
            if not settingText then
                history.StopNavigating()

            // A typed space or operator ends the word: the completion list closes. Else it stays
            // open over the rest of the line, and Enter puts its item in place of all of it.
            match e.Changes |> Seq.tryExactlyOne with
            | Some change when change.NewLength = 1 && change.OldLength = 0 ->
                let c = change.NewText[0]

                if not (Lexer.isIdentifierChar c) && c <> '.' && c <> '#' && completion.IsCompletionActive view then
                    view.VisualElement.Dispatcher.BeginInvoke(
                        Action(fun () ->
                            match completion.GetSession view with
                            | null -> ()
                            | session when not session.IsDismissed -> session.Dismiss()
                            | _ -> ())
                    )
                    |> ignore
            | _ -> ()

            // A typed character that starts or ends an argument asks for signature help. After the
            // change, so that the caret is after the character.
            match e.Changes |> Seq.tryExactlyOne with
            | Some change when not settingText && change.OldLength = 0 && SignatureHelp.isTrigger change.NewText ->
                view.VisualElement.Dispatcher.BeginInvoke(Action(fun () -> SignatureHelp.request signatureHelp view)) |> ignore
            | _ -> ()

            if e.After.Length = 0 then
                checkTimer.Stop()
                clearErrors ()
            else
                checkTimer.Stop()
                checkTimer.Start()

            updateHeight ())

        checkTimer.Tick.Add(fun _ -> check ())

        view.LayoutChanged.Add(fun _ -> updateHeight ())
        updateHeight ()

    member _.Control = root :> FrameworkElement

    /// Show the texts for the keys again (after a change of the settings).
    member _.RefreshKeyTexts() = placeholder.Text <- placeholderText ()

    /// The height of one line, in device-independent pixels.
    member _.LineHeight = if view.LineHeight > 0.0 then view.LineHeight else 16.0

    /// The lines that the user pinned by dragging (0: the box follows the code).
    member _.PinnedLines
        with get () = pinnedLines
        and set (value: int) =
            pinnedLines <- max 0 value
            updateHeight ()

    /// The lines that the box can grow to by itself; the window sets it from its height.
    member _.AvailableLines
        with get () = availableLines
        and set (value: int) =
            if value <> availableLines then
                availableLines <- max 3 value
                updateHeight ()

    /// The box's height now.
    member _.CurrentLines = int (Math.Round((host.HostControl.ActualHeight - 6.0) / (if view.LineHeight > 0.0 then view.LineHeight else 16.0)))
    member _.VsTextView = viewAdapter
    member _.History = history
    member _.Text = text ()
    member _.HasFocus = host.HostControl.IsKeyboardFocusWithin

    member _.SetText(value: string) = setText value true

    member _.Focus() =
        Keyboard.Focus(view.VisualElement) |> ignore

    /// Types text at the caret.
    member _.Insert(value: string) =
        let position = view.Caret.Position.BufferPosition.Position
        view.TextBuffer.Insert(position, value) |> ignore
        Keyboard.Focus(view.VisualElement) |> ignore

    /// Runs code as if it were typed here: it goes into the history. The input keeps its text.
    member _.Run(code: string) =
        let code = Submission.stripDoubleSemicolon code

        if not (String.IsNullOrWhiteSpace code) then
            remember code

            onSubmit code

    member _.Submit() = submit true

    /// The first error or warning in the input, and how many more; None when there are none.
    [<CLIEvent>]
    member _.ErrorsChanged = errorsChanged.Publish

    /// Esc in the input box (no completion list open): it clears the input.
    member _.Escaped = escaped.Publish

    /// Checks the input again: the session's bindings changed.
    member _.Recheck() =
        if view.TextBuffer.CurrentSnapshot.Length > 0 then
            check ()

    member _.Close() =
        checkTimer.Stop()

        if not (isNull checking) then
            checking.Cancel()
            checking <- null

        // The adapter owns the view: CloseView also ends the command chain and the view host.
        try
            viewAdapter.RemoveCommandFilter filter |> ignore
            viewAdapter.CloseView() |> ignore
        with e ->
            Log.exn "close input" e
