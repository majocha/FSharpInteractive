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

let private menuItem (header: string) (action: unit -> unit) =
    let item = MenuItem(Header = header)
    item.Click.Add(fun _ -> action ())
    item

let private contextMenu (services: Services) (info: ValueInfo) =
    let menu = Controls.contextMenu ()
    menu.Items.Add(menuItem "Copy value" (fun () -> Controls.copyToClipboard info.text)) |> ignore
    menu.Items.Add(menuItem "Copy name" (fun () -> Controls.copyToClipboard info.name)) |> ignore
    menu.Items.Add(menuItem "Copy as F#" (fun () -> Controls.copyToClipboard $"{info.name}: {info.typeName} = {info.text}")) |> ignore

    if not (String.IsNullOrEmpty info.name) && not (info.name.StartsWith "[") then
        menu.Items.Add(Separator()) |> ignore
        menu.Items.Add(menuItem "Insert name into input" (fun () -> services.Insert info.name)) |> ignore

    menu

let rec private row (services: Services) (parent: Panel) (info: ValueInfo) : FrameworkElement =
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

    let label = TextBlock(FontFamily = Palette.CodeFont, FontSize = Palette.CodeSize, TextTrimming = TextTrimming.CharacterEllipsis)
    let children = StackPanel(Margin = Thickness(14.0, 0.0, 0.0, 0.0), Visibility = Visibility.Collapsed)
    let header = DockPanel(Background = Brushes.Transparent, Cursor = (if expandable || info.kind = "more" then Cursors.Hand else Cursors.Arrow))
    DockPanel.SetDock(arrow, Dock.Left)
    header.Children.Add arrow |> ignore
    header.Children.Add label |> ignore
    header.ToolTip <- $"{info.name}: {info.typeName}{Environment.NewLine}{info.text}"
    header.ContextMenu <- contextMenu services info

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
                    target.Children.Insert(position, TextBlock(Text = "Cannot show this value now.", Foreground = Palette.Error))
                else
                    t.Result |> Array.iteri (fun i child -> target.Children.Insert(position + i, row services target child))

                thenDo ()),
            TaskScheduler.FromCurrentSynchronizationContext()
        )
        |> ignore

    header.MouseLeftButtonUp.Add(fun e ->
        e.Handled <- true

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
                    load children 0 ignore)

    container.Children.Add header |> ignore
    container.Children.Add children |> ignore
    container :> FrameworkElement

/// A panel with one row per value.
let create (services: Services) (items: ValueInfo seq) =
    let panel = StackPanel()

    for info in items do
        panel.Children.Add(row services panel info) |> ignore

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
                panel.Children.Add(TextBlock(Text = "Cannot show this value now. Run it again.", Foreground = Palette.Error)) |> ignore
            elif t.Result.Length = 0 then
                panel.Children.Add(TextBlock(Text = "(no members)", Foreground = Palette.Dim)) |> ignore
            else
                for child in t.Result do
                    panel.Children.Add(row services panel child) |> ignore),
        TaskScheduler.FromCurrentSynchronizationContext()
    )
    |> ignore

    panel
