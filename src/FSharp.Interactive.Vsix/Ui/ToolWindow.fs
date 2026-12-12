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
            IsDebuggerAttached = fun () -> false
            IsPausedInDebugger = fun () -> false
            OpenSettings = ignore
        }

[<Guid(ToolWindowIds.WindowGuid)>]
type InteractiveToolWindow() as this =
    inherit ToolWindowPane(null)

    let mutable control: InteractiveControl.InteractiveControl = null

    do
        this.Caption <- "F# Interactive"
        this.BitmapImageMoniker <- KnownMonikers.FSInteractiveWindow

    member _.Control = control

    override this.OnCreate() =
        base.OnCreate()

        try
            control <- InteractiveControl.InteractiveControl(SessionManager.Instance, ToolWindowIds.host)
            this.Content <- control
            SessionManager.Instance.Start()
        with e ->
            Log.exn "tool window" e
            this.Content <- System.Windows.Controls.TextBlock(Text = $"F# Interactive could not open: {e.Message}", Margin = System.Windows.Thickness 8.0)

    override this.OnToolWindowCreated() =
        base.OnToolWindowCreated()

        match this.Frame with
        | :? IVsWindowFrame as frame ->
            let mutable editor = ToolWindowIds.TextEditorCommandUI
            frame.SetGuidProperty(int __VSFPROPID.VSFPROPID_InheritKeyBindings, &editor) |> ignore
        | _ -> ()

    /// Keys go through VS command routing; this window does not pre-translate them.
    override _.PreProcessMessage(_msg) = false

    override this.Dispose(disposing: bool) =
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

    interface IOleCommandTarget with
        member this.QueryStatus(pguidCmdGroup: byref<Guid>, cCmds: uint32, prgCmds: OLECMD[], pCmdText: nativeint) =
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
