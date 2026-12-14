/// The context menus of the window, as Visual Studio shows them: the menus of
/// FSharpInteractive.vsct. Visual Studio draws them in its theme, with its separators, the icons,
/// the access keys and the keys of standard commands. Each time a menu opens, it gets a command
/// target that runs its items for one session, cell, picture or value.
module FSharp.Interactive.Ui.VsMenu

open System
open System.Windows
open System.Windows.Controls
open System.Windows.Input
open System.Windows.Threading

open Microsoft.VisualStudio
open Microsoft.VisualStudio.OLE.Interop
open Microsoft.VisualStudio.Shell
open Microsoft.VisualStudio.Shell.Interop

open FSharp.Interactive

/// The command set of FSharpInteractive.vsct.
let CmdSet = Guid("3f0c9a6e-7d2b-4c1e-9b8a-5e4d3c2b1a09")

/// The menus and their items (the IDSymbols of FSharpInteractive.vsct).
module Ids =
    let ToolbarMenu = 0x1010
    let CellMenu = 0x1020
    let TranscriptMenu = 0x1030
    let PictureMenu = 0x1040
    let ValueMenu = 0x1050

    let SaveAsScript = 0x0120
    let SaveAsNotebook = 0x0121
    let CopyTranscript = 0x0122
    let ResetWithDebugging = 0x0123
    let NewSessionHere = 0x0124
    let RenameSession = 0x0125
    let CloseSession = 0x0126
    let OpenSettings = 0x0127
    let OpenLog = 0x0128
    let RunToHere = 0x0129
    let RestartAndRunToHere = 0x012A
    let MoveCellUp = 0x012B
    let MoveCellDown = 0x012C
    let DeleteCell = 0x012D
    let ClearTranscript = 0x012E
    let CopyPicture = 0x012F
    let SavePictureAs = 0x0130
    let CopyValue = 0x0131
    let CopyName = 0x0132
    let CopyAsFSharp = 0x0133
    let InsertName = 0x0134
    let CopyAllAsFSharp = 0x0135

/// An item of a menu: what it does, and its state when the menu opens.
type Item =
    {
        Group: Guid
        Id: int
        Run: unit -> unit
        Enabled: bool
        Visible: bool
    }

/// An item of this extension's command set.
let item (id: int) (run: unit -> unit) = { Group = CmdSet; Id = id; Run = run; Enabled = true; Visible = true }

/// A standard command of Visual Studio (Copy, Select All, Find) in a menu of this extension.
let standard (id: VSConstants.VSStd97CmdID) (run: unit -> unit) =
    { Group = VSConstants.GUID_VSStandardCommandSet97; Id = int id; Run = run; Enabled = true; Visible = true }

let enabled (value: bool) (i: Item) = { i with Enabled = value }
let visible (value: bool) (i: Item) = { i with Visible = value }

/// Runs the items of one menu. Commands that are not in the menu go on to the usual targets.
type private Target(items: Item list) =
    let find (group: Guid) (id: uint32) =
        items |> List.tryFind (fun i -> i.Group = group && uint32 i.Id = id)

    interface IOleCommandTarget with
        member _.QueryStatus(pguidCmdGroup: byref<Guid>, cCmds: uint32, prgCmds: OLECMD[], _pCmdText: nativeint) =
            let mutable result = VSConstants.S_OK

            for k in 0 .. int cCmds - 1 do
                match find pguidCmdGroup prgCmds[k].cmdID with
                | Some i ->
                    prgCmds[k].cmdf <-
                        uint32 OLECMDF.OLECMDF_SUPPORTED
                        ||| (if i.Enabled then uint32 OLECMDF.OLECMDF_ENABLED else 0u)
                        ||| (if i.Visible then 0u else uint32 OLECMDF.OLECMDF_INVISIBLE)
                | None -> result <- int Constants.OLECMDERR_E_NOTSUPPORTED

            result

        member _.Exec(pguidCmdGroup: byref<Guid>, nCmdID: uint32, _nCmdexecopt: uint32, _pvaIn: nativeint, _pvaOut: nativeint) =
            match find pguidCmdGroup nCmdID with
            | Some i ->
                // After the menu closes: an item can open a dialog.
                Dispatcher.CurrentDispatcher.BeginInvoke(Action(fun () -> try i.Run() with e -> Log.exn "menu item" e)) |> ignore
                VSConstants.S_OK
            | None -> int Constants.OLECMDERR_E_NOTSUPPORTED

/// Shows the menu at a point of `owner` (in the element's own units).
let show (menu: int) (owner: UIElement) (at: Point) (items: Item list) =
    ThreadHelper.ThrowIfNotOnUIThread()

    match Package.GetGlobalService(typeof<SVsUIShell>) with
    | :? IVsUIShell as shell ->
        // Screen pixels: PointToScreen includes the scale of the display.
        let p = owner.PointToScreen at
        let mutable guid = CmdSet
        let points = [| POINTS(x = int16 (Math.Round p.X), y = int16 (Math.Round p.Y)) |]
        let hr = shell.ShowContextMenu(0u, &guid, menu, points, Target items)

        if ErrorHandler.Failed hr then
            Log.write $"menu 0x{menu:X}: ShowContextMenu failed, 0x{hr:X8}"
    | _ -> Log.write "menu: no IVsUIShell"

/// Shows the menu below `owner`, for a button that opens a menu.
let showBelow (menu: int) (owner: FrameworkElement) (items: Item list) =
    show menu owner (Point(0.0, owner.ActualHeight)) items

/// The event that opened a menu last. A ContextMenuOpening event goes to all the elements on its route.
let mutable private lastOpening: obj = null

/// The menu of `owner` for a right-click, Shift+F10 and the Menu key. `items` makes the items
/// when the menu opens. `keyboardAt` gives the point (in `owner`) for Shift+F10 and the Menu key,
/// for example the end of the selection. With None, the menu opens at the top-left corner.
let attachAt (menu: int) (owner: FrameworkElement) (keyboardAt: unit -> Point option) (items: unit -> Item list) =
    // WPF raises ContextMenuOpening only for an element that has a ContextMenu. This one never
    // shows: the handler stops it.
    owner.ContextMenu <- ContextMenu()

    let opening (e: ContextMenuEventArgs) =
        // The event bubbles. When an inner element (a picture in the transcript) has a menu, only
        // that menu opens.
        if not (obj.ReferenceEquals(e, lastOpening)) then
            lastOpening <- e
            e.Handled <- true
            // From the keyboard, the cursor position is -1. CursorLeft is relative to the element
            // that raised the event, which can be a child: the mouse position is relative to `owner`.
            let at =
                if e.CursorLeft < 0.0 then
                    keyboardAt () |> Option.defaultValue (Point(0.0, 0.0))
                else
                    Mouse.GetPosition owner
            let items = items ()
            // After WPF ends the right-click: the menu has its own message loop.
            owner.Dispatcher.BeginInvoke(Action(fun () -> show menu owner at items)) |> ignore

    // Also when a control in the element (the text of the transcript) handled the event first.
    owner.AddHandler(FrameworkElement.ContextMenuOpeningEvent, ContextMenuEventHandler(fun _ e -> opening e), true)

/// The menu of `owner` for a right-click, Shift+F10 and the Menu key. From the keyboard, it opens
/// at the top-left corner of `owner`.
let attach (menu: int) (owner: FrameworkElement) (items: unit -> Item list) =
    attachAt menu owner (fun () -> None) items
