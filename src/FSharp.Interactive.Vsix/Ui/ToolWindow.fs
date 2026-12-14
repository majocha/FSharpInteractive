namespace FSharp.Interactive.Ui

open System
open System.ComponentModel.Design
open System.Runtime.InteropServices
open System.Windows.Input

open Microsoft.VisualStudio
open Microsoft.VisualStudio.Imaging
open Microsoft.VisualStudio.OLE.Interop
open Microsoft.VisualStudio.Shell
open Microsoft.VisualStudio.Shell.Interop

open FSharp.Interactive

module ToolWindowIds =
    [<Literal>]
    let WindowGuid = "6b1e3c55-4a8f-4a52-9d3e-2f7b9a8c1d40"

    /// The text editor's command UI context: the window gets the editor's key bindings (Enter,
    /// arrows, Tab...), so the input box works like an editor.
    let TextEditorCommandUI = Guid("8B382828-6202-11d1-8870-0000F87579D2")

    /// Set by the package before the window opens.
    let mutable host: InteractiveControl.Host =
        {
            AttachDebugger = ignore
            DetachDebugger = ignore
            IsDebuggerAttached = fun _ -> false
            IsPausedInDebugger = fun _ -> false
            OpenSettings = ignore
            LoadProject = fun _ _ -> ()
            NewSession = ignore
            EditSession = ignore
            CloseSession = ignore
        }

    /// A window of a session closed for good (its X): the package ends the session.
    let mutable closed: SessionManager -> unit = ignore

    /// Visual Studio closes: its windows close, but their sessions come back the next time.
    let mutable shuttingDown = false

/// The frame tells the window when it shows and hides (`__FRAMESHOW`). When the user closes the
/// window, the notices are BeforeWinHidden and Hidden; a change of the window layout sends neither.
type internal FrameNotify(next: IVsWindowFrameNotify3, shown: int -> unit) =
    interface IVsWindowFrameNotify3 with
        member _.OnShow(fShow) =
            shown fShow
            if isNull next then VSConstants.S_OK else next.OnShow fShow

        member _.OnMove(x, y, w, h) =
            if isNull next then VSConstants.S_OK else next.OnMove(x, y, w, h)

        member _.OnSize(x, y, w, h) =
            if isNull next then VSConstants.S_OK else next.OnSize(x, y, w, h)

        member _.OnDockableChange(fDockable, x, y, w, h) =
            if isNull next then VSConstants.S_OK else next.OnDockableChange(fDockable, x, y, w, h)

        member _.OnClose(pgrfSaveOptions: byref<uint32>) =
            if isNull next then VSConstants.S_OK else next.OnClose(&pgrfSaveOptions)

/// The window of a session. Each session has its window: an instance of this tool window, with
/// the session's id as its instance number. Visual Studio docks, tabs, floats and restores them.
[<Guid(ToolWindowIds.WindowGuid)>]
type InteractiveToolWindow() as this =
    inherit ToolWindowPane(null)

    let mutable control: InteractiveControl.InteractiveControl = null
    let mutable session: SessionManager = null
    let mutable nameChanged: IDisposable = null

    // The frame needs content when it is made; the control comes when the instance number is known.
    let content = System.Windows.Controls.Border()

    /// The user has the window open: shown, and not closed since.
    let mutable isOpen = false

    // A close sends BeforeWinHidden, then Hidden. A tab behind another tab also gets Hidden.
    let mutable closing = false

    /// Visual Studio has a window layout for debugging and one for design. A window that the user
    /// opened in one layout is not in the other, and so it went away when debugging started. The
    /// window that is open stays open when the layout changes.
    let layoutChanged =
        EventHandler<UIContextChangedEventArgs>(fun _ e ->
            Log.write $"window: debugging {e.Activated}, open {isOpen}"

            if isOpen then
                ThreadHelper.JoinableTaskFactory.StartOnIdle(fun () ->
                    match this.Frame with
                    | :? IVsWindowFrame as frame when frame.IsVisible() <> VSConstants.S_OK -> frame.ShowNoActivate() |> ignore
                    | _ -> ())
                |> ignore)

    do
        this.Content <- content
        this.Caption <- "F# Interactive"
        this.BitmapImageMoniker <- KnownMonikers.FSInteractiveWindow

    member _.Control = control

    member _.Session = session

    /// The window knows its instance number only when its frame exists: the session comes then.
    member private this.CreateControl(frame: IVsWindowFrame) =
        try
            let id =
                match frame.GetProperty(int __VSFPROPID.VSFPROPID_MultiInstanceToolNum) with
                | 0, (:? int as n) -> n
                | 0, (:? uint32 as n) -> int n
                | _ -> 0

            session <- Sessions.get id
            Log.write $"window {id}: {session.Name}"
            this.Caption <- session.Name

            nameChanged <-
                session.NameChanged.Subscribe(fun () ->
                    this.Caption <- session.Name
                    frame.SetProperty(int __VSFPROPID.VSFPROPID_Caption, session.Name) |> ignore)

            control <- InteractiveControl.InteractiveControl(session, ToolWindowIds.host)

            // The session of the window with the focus is the active one: commands without a
            // script go to it. Not a tab that comes to the front: code that runs shows its window.
            control.IsKeyboardFocusWithinChanged.Add(fun e ->
                if e.NewValue = box true then
                    Sessions.activate session)

            content.Child <- control
            session.Start()
        with e ->
            Log.exn "tool window" e
            content.Child <- System.Windows.Controls.TextBlock(Text = $"F# Interactive could not open: {e.Message}", Margin = System.Windows.Thickness 8.0)

    override this.OnToolWindowCreated() =
        base.OnToolWindowCreated()

        match this.Frame with
        | :? IVsWindowFrame as frame ->
            this.CreateControl frame

            let mutable editor = ToolWindowIds.TextEditorCommandUI
            frame.SetGuidProperty(int __VSFPROPID.VSFPROPID_InheritKeyBindings, &editor) |> ignore

            let next =
                match frame.GetProperty(int __VSFPROPID.VSFPROPID_ViewHelper) with
                | 0, (:? IVsWindowFrameNotify3 as n) -> n
                | _ -> null

            let shown (fShow: int) =
                let wasOpen = isOpen

                if fShow = int __FRAMESHOW2.FRAMESHOW_BeforeWinHidden then closing <- true
                elif fShow = int __FRAMESHOW.FRAMESHOW_Hidden && closing then isOpen <- false
                elif fShow = int __FRAMESHOW.FRAMESHOW_WinClosed then isOpen <- false
                elif fShow = int __FRAMESHOW.FRAMESHOW_WinShown then
                    isOpen <- true
                    closing <- false

                // VS raises many frame events (each tab change raises two): only a change of the
                // open state goes to the log.
                if isOpen <> wasOpen || fShow = int __FRAMESHOW.FRAMESHOW_DestroyMultInst then
                    Log.write $"window {(if isNull session then -1 else session.Id)}: show {fShow}, open {isOpen}"

                // The user closed the window of a session other than the first: the session ends.
                if fShow = int __FRAMESHOW.FRAMESHOW_DestroyMultInst && not ToolWindowIds.shuttingDown
                   && not (isNull session) && session.Id <> 0 then
                    ToolWindowIds.closed session

            frame.SetProperty(int __VSFPROPID.VSFPROPID_ViewHelper, FrameNotify(next, shown)) |> ignore
            isOpen <- frame.IsVisible() = VSConstants.S_OK
            KnownUIContexts.DebuggingContext.add_UIContextChanged layoutChanged
        | _ -> ()

    /// Keys go through VS command routing; this window does not pre-translate them.
    override _.PreProcessMessage(_msg) = false

    override this.Dispose(disposing: bool) =
        if disposing then
            KnownUIContexts.DebuggingContext.remove_UIContextChanged layoutChanged

            if not (isNull nameChanged) then
                nameChanged.Dispose()

        if disposing && not (isNull control) then
            control.Close()

        base.Dispose disposing

    member private this.BaseTarget =
        match base.GetService(typeof<IMenuCommandService>) with
        | :? IOleCommandTarget as target -> target
        | _ -> null

    member private this.InputTarget =
        if not (isNull control) && not (isNull control.Input) && control.Input.HasFocus then
            control.Input.VsTextView :?> IOleCommandTarget
        else
            null

    /// Find in the transcript: Ctrl+F (also in the input box), F3, Shift+F3.
    member private this.FindCommand(group: Guid, id: uint32) =
        if isNull control || group <> VSConstants.GUID_VSStandardCommandSet97 then None
        elif id = uint32 VSConstants.VSStd97CmdID.Find then Some "find"
        elif id = uint32 VSConstants.VSStd97CmdID.FindNext && control.FindIsOpen then Some "next"
        elif id = uint32 VSConstants.VSStd97CmdID.FindPrev && control.FindIsOpen then Some "previous"
        else None

    /// Tab, Shift+Tab and Esc in the transcript: they go through the buttons of the cells. Without
    /// this, Visual Studio gives them to the input box, as editor commands.
    member private this.TranscriptKeyCommand(group: Guid, id: uint32) =
        if isNull control || not control.TranscriptHasFocus || group <> VSConstants.VSStd2K then None
        elif id = uint32 VSConstants.VSStd2KCmdID.TAB then Some(Key.Tab, false)
        elif id = uint32 VSConstants.VSStd2KCmdID.BACKTAB then Some(Key.Tab, true)
        elif id = uint32 VSConstants.VSStd2KCmdID.CANCEL && control.CellButtonHasFocus then Some(Key.Escape, false)
        else None

    interface IOleCommandTarget with
        member this.QueryStatus(pguidCmdGroup: byref<Guid>, cCmds: uint32, prgCmds: OLECMD[], pCmdText: nativeint) =
            if (this.FindCommand(pguidCmdGroup, prgCmds[0].cmdID)).IsSome
               || (this.TranscriptKeyCommand(pguidCmdGroup, prgCmds[0].cmdID)).IsSome then
                prgCmds[0].cmdf <- uint32 (OLECMDF.OLECMDF_SUPPORTED ||| OLECMDF.OLECMDF_ENABLED)
                VSConstants.S_OK
            else

            match this.InputTarget with
            | null ->
                let transcript = not (isNull control) && control.TranscriptHasFocus

                if transcript
                   && pguidCmdGroup = VSConstants.GUID_VSStandardCommandSet97
                   && (prgCmds[0].cmdID = uint32 VSConstants.VSStd97CmdID.Copy || prgCmds[0].cmdID = uint32 VSConstants.VSStd97CmdID.SelectAll) then
                    prgCmds[0].cmdf <- uint32 (OLECMDF.OLECMDF_SUPPORTED ||| OLECMDF.OLECMDF_ENABLED)
                    VSConstants.S_OK
                else
                    match this.BaseTarget with
                    | null -> int Constants.OLECMDERR_E_NOTSUPPORTED
                    | target -> target.QueryStatus(&pguidCmdGroup, cCmds, prgCmds, pCmdText)
            | target -> target.QueryStatus(&pguidCmdGroup, cCmds, prgCmds, pCmdText)

        member this.Exec(pguidCmdGroup: byref<Guid>, nCmdID: uint32, nCmdexecopt: uint32, pvaIn: nativeint, pvaOut: nativeint) =
            match this.FindCommand(pguidCmdGroup, nCmdID) with
            | Some "find" ->
                control.ShowFind()
                VSConstants.S_OK
            | Some command ->
                control.FindNext((command = "next"))
                VSConstants.S_OK
            | None ->

            match this.TranscriptKeyCommand(pguidCmdGroup, nCmdID) with
            | Some(key, shift) ->
                // After the last button, Tab goes to the input box.
                if not (control.TranscriptKey(key, shift)) && key = Key.Tab && not shift then
                    control.FocusInput()

                VSConstants.S_OK
            | None ->

            // In the find box, Enter and Esc come as editor commands (the window has the editor's keys).
            if not (isNull control) && control.FindHasFocus && pguidCmdGroup = VSConstants.VSStd2K
               && (nCmdID = uint32 VSConstants.VSStd2KCmdID.RETURN || nCmdID = uint32 VSConstants.VSStd2KCmdID.CANCEL) then
                if nCmdID = uint32 VSConstants.VSStd2KCmdID.CANCEL then control.CloseFind()
                else control.FindNext(not (Keyboard.Modifiers.HasFlag ModifierKeys.Shift))
                VSConstants.S_OK
            else

            match this.InputTarget with
            | null ->
                let transcript = not (isNull control) && control.TranscriptHasFocus

                if transcript && pguidCmdGroup = VSConstants.GUID_VSStandardCommandSet97 && nCmdID = uint32 VSConstants.VSStd97CmdID.Copy then
                    ApplicationCommands.Copy.Execute(null, control.Viewer)
                    VSConstants.S_OK
                elif transcript && pguidCmdGroup = VSConstants.GUID_VSStandardCommandSet97 && nCmdID = uint32 VSConstants.VSStd97CmdID.SelectAll then
                    ApplicationCommands.SelectAll.Execute(null, control.Viewer)
                    VSConstants.S_OK
                else
                    match this.BaseTarget with
                    | null -> int Constants.OLECMDERR_E_NOTSUPPORTED
                    | target -> target.Exec(&pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut)
            | target -> target.Exec(&pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut)
