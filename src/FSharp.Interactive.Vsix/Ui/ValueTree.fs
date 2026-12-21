/// Values as an expandable tree: records, unions, collections, objects. Children come from the host
/// when a row opens.
module FSharp.Interactive.Ui.ValueTree

open System
open System.Threading.Tasks
open System.Windows
open System.Windows.Controls
open System.Windows.Documents
open System.Windows.Input
open System.Windows.Media

open FSharp.Interactive
open FSharp.Interactive.Protocol

type Services =
    {
        Expand: int -> Task<ValueInfo[]>
        /// Puts text into the input box.
        Insert: string -> unit
    }

/// The session process that had the value ended.
type EarlierSessionException() =
    inherit InvalidOperationException("The value is from an earlier session. To show it, run the code again.")

/// The text to show when a request for a value gave nothing: `text`, or the reason when it is known.
let failure (request: Task) (text: string) =
    match request.Exception with
    | null -> text
    | e ->
        match e.GetBaseException() with
        | :? EarlierSessionException as earlier -> earlier.Message
        | _ -> text

/// The header of a row. It can have the keyboard focus, so screen readers and UI Automation must
/// see it: a tree item with the name of the value.
type private RowPeer(owner: DockPanel) =
    inherit Automation.Peers.FrameworkElementAutomationPeer(owner)
    override _.GetAutomationControlTypeCore() = Automation.Peers.AutomationControlType.TreeItem
    override _.GetClassNameCore() = "ValueRow"

type private RowHeader() =
    inherit DockPanel()
    override this.OnCreateAutomationPeer() = RowPeer(this)

/// The menu of a value (VsMenu.Ids.ValueMenu in FSharpInteractive.vsct). `all` is the values of the
/// Values panel, for a row at its top level.
let private menuItems (services: Services) (all: ValueInfo[] option) (info: ValueInfo) () =
    // An element of a collection ("[0]") has no name to insert.
    let named = not (String.IsNullOrEmpty info.name) && not (info.name.StartsWith "[")
    // A function or an object has no code. A value from a transcript that an earlier version saved
    // has none either.
    let hasCode = not (isNull info.code)

    let copyAll () =
        let values = all |> Option.defaultValue [||] |> Seq.map (fun v -> v.name, v.typeName, v.code, v.codeNeedsType)
        Controls.copyToClipboard (Logic.Echo.letBindings values)

    [ VsMenu.item VsMenu.Ids.CopyValue (fun () -> Controls.copyToClipboard info.text)
      VsMenu.item VsMenu.Ids.CopyName (fun () -> Controls.copyToClipboard info.name)
      VsMenu.item VsMenu.Ids.CopyAsFSharp (fun () -> Controls.copyToClipboard (Logic.Echo.letBinding info.name (if info.codeNeedsType then info.typeName else "") info.code))
      |> VsMenu.enabled hasCode
      VsMenu.item VsMenu.Ids.CopyAllAsFSharp copyAll |> VsMenu.visible all.IsSome
      VsMenu.item VsMenu.Ids.InsertName (fun () -> services.Insert info.name) |> VsMenu.visible named ]

let rec private row (services: Services) (all: ValueInfo[] option) (parent: Panel) (info: ValueInfo) : FrameworkElement =
    let container = StackPanel()
    let expandable = info.handle > 0 && info.kind <> "more"

    let arrow =
        TextBlock(
            Text = (if expandable then "▸" else ""),
            Width = 14.0,
            Foreground = Palette.Dim,
            FontFamily = FontFamily "Segoe UI Symbol",
            VerticalAlignment = VerticalAlignment.Center
        )

    let label =
        TextBlock(
            FontFamily = Palette.CodeFont,
            FontSize = Palette.CodeSize,
            FontWeight = Palette.CodeFormat.Weight,
            FontStyle = Palette.CodeFormat.Style,
            FontStretch = Palette.CodeFormat.Stretch,
            TextTrimming = TextTrimming.CharacterEllipsis
        )
    let children = StackPanel(Margin = Thickness(14.0, 0.0, 0.0, 0.0), Visibility = Visibility.Collapsed)
    // Focusable: Tab, Up and Down go from row to row, Enter opens a row, and Shift+F10 opens its menu.
    let header =
        RowHeader(Background = Brushes.Transparent, Cursor = (if expandable || info.kind = "more" then Cursors.Hand else Cursors.Arrow), Focusable = true)
    DockPanel.SetDock(arrow, Dock.Left)
    header.Children.Add arrow |> ignore
    header.Children.Add label |> ignore
    header.ToolTip <- $"{info.name}: {info.typeName}{Environment.NewLine}{info.text}"
    VsMenu.attachAt VsMenu.Ids.ValueMenu header (fun () -> Some(Point(14.0, header.ActualHeight))) (menuItems services all info)
    System.Windows.Automation.AutomationProperties.SetName(header, $"{info.name}: {info.typeName} = {info.text}")

    if info.kind = "more" then
        label.Inlines.Add(Run("… " + info.text, Foreground = Palette.Accent))
    else
        label.Inlines.Add(Run(info.name, Foreground = Palette.Foreground))

        if not (String.IsNullOrEmpty info.typeName) then
            label.Inlines.Add(Run(": ", Foreground = Palette.Dim))
            label.Inlines.Add(Run(info.typeName, Foreground = Palette.TypeName))

        label.Inlines.Add(Run(" = ", Foreground = Palette.Dim))
        label.Inlines.AddRange(Controls.codeInlines info.text)

    let mutable loaded = false

    let load (target: Panel) (position: int) (thenDo: unit -> unit) =
        let pending = TextBlock(Text = "…", Foreground = Palette.Dim, Margin = Thickness(14.0, 0.0, 0.0, 0.0))
        target.Children.Insert(position, pending)

        services.Expand(info.handle).ContinueWith(
            (fun (t: Task<ValueInfo[]>) ->
                target.Children.Remove pending

                if t.IsFaulted || t.IsCanceled then
                    target.Children.Insert(position, TextBlock(Text = failure t "Cannot show this value now.", Foreground = Palette.Error))
                else
                    t.Result |> Array.iteri (fun i child -> target.Children.Insert(position + i, row services None target child))

                thenDo ()),
            TaskScheduler.FromCurrentSynchronizationContext()
        )
        |> ignore

    let activate () =
        if info.kind = "more" then
            // The next page replaces the "more" row in the same list.
            let position = parent.Children.IndexOf container
            parent.Children.Remove container
            load parent (max 0 position) ignore
        elif expandable then
            if children.Visibility = Visibility.Visible then
                children.Visibility <- Visibility.Collapsed
                arrow.Text <- "▸"
            else
                children.Visibility <- Visibility.Visible
                arrow.Text <- "▾"

                if not loaded then
                    loaded <- true
                    load children 0 ignore

    header.MouseLeftButtonUp.Add(fun e ->
        e.Handled <- true
        header.Focus() |> ignore
        activate ())

    header.KeyDown.Add(fun e ->
        match e.Key with
        | Key.Enter
        | Key.Space ->
            e.Handled <- true
            activate ()
        | Key.Down
        | Key.Up ->
            e.Handled <- true
            let direction = if e.Key = Key.Down then FocusNavigationDirection.Next else FocusNavigationDirection.Previous

            // The first and the last row keep the focus: Up and Down stay in the values.
            if header.MoveFocus(TraversalRequest direction) && not (Keyboard.FocusedElement :? RowHeader) then
                header.Focus() |> ignore
        | _ -> ())

    container.Children.Add header |> ignore
    container.Children.Add children |> ignore
    container :> FrameworkElement

/// A panel with one row per value: the Values panel.
let create (services: Services) (items: ValueInfo seq) =
    let panel = StackPanel()
    let all = Array.ofSeq items

    for info in all do
        panel.Children.Add(row services (Some all) panel info) |> ignore

    panel

/// The children of one value, shown open, as under an expanded `val` line.
let createExpanded (services: Services) (handle: int) =
    let panel = StackPanel()
    let pending = TextBlock(Text = "…", Foreground = Palette.Dim)
    panel.Children.Add pending |> ignore

    services.Expand(handle).ContinueWith(
        (fun (t: Task<ValueInfo[]>) ->
            panel.Children.Clear()

            if t.IsFaulted || t.IsCanceled then
                panel.Children.Add(TextBlock(Text = failure t "Cannot show this value now. Run it again.", Foreground = Palette.Error)) |> ignore
            elif t.Result.Length = 0 then
                panel.Children.Add(TextBlock(Text = "(no members)", Foreground = Palette.Dim)) |> ignore
            else
                for child in t.Result do
                    panel.Children.Add(row services None panel child) |> ignore),
        TaskScheduler.FromCurrentSynchronizationContext()
    )
    |> ignore

    panel
