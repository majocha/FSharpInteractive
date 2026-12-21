/// The F# Interactive window's content: toolbar with session status, the transcript, the
/// variables panel and the input box.
module FSharp.Interactive.Ui.InteractiveControl

open System
open System.Collections.Generic
open System.IO
open System.Text
open System.Threading.Tasks
open System.Windows
open System.Windows.Controls
open System.Windows.Controls.Primitives
open System.Windows.Documents
open System.Windows.Input
open System.Windows.Markup
open System.Windows.Media
open System.Windows.Threading

open Microsoft.VisualStudio.Imaging
open Microsoft.VisualStudio.Imaging.Interop
open Microsoft.VisualStudio.PlatformUI

open FSharp.Interactive
open FSharp.Interactive.Protocol
open FSharp.Interactive.Logic

/// What the window needs from the rest of the extension.
type Host =
    {
        AttachDebugger: SessionManager -> unit
        DetachDebugger: SessionManager -> unit
        IsDebuggerAttached: SessionManager -> bool
        /// The debugger is attached to the session and stopped (a breakpoint, a step).
        IsPausedInDebugger: SessionManager -> bool
        OpenSettings: unit -> unit
        /// Load into the session the project at a path (a project dropped on the window).
        LoadProject: SessionManager -> string -> unit
        /// Opens a new session in its own window.
        NewSession: unit -> unit
        /// Asks for the name and the options of the session.
        EditSession: SessionManager -> unit
        /// Ends the session and closes its window.
        CloseSession: SessionManager -> unit
    }

let private layout =
    $"""
<Grid {Controls.xmlns} Background="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolWindowBackgroundBrushKey}}}}"
      TextElement.Foreground="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolWindowTextBrushKey}}}}">
  <Grid.RowDefinitions>
    <RowDefinition Height="Auto"/>
    <RowDefinition Height="*"/>
    <RowDefinition Height="Auto"/>
  </Grid.RowDefinitions>

  <Border Grid.Row="0" Padding="4,3"
          Background="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarGradientBeginBrushKey}}}}"
          BorderBrush="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolWindowBorderBrushKey}}}}" BorderThickness="0,0,0,1">
    <DockPanel LastChildFill="False">
      <StackPanel Orientation="Horizontal" DockPanel.Dock="Left">
        <Button x:Name="RunButton" AutomationProperties.Name="Run" Style="{{StaticResource ToolButton}}" ToolTip="Run the input">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Run}}" Width="16" Height="16"/>
        </Button>
        <Button x:Name="StopButton" AutomationProperties.Name="Stop" Style="{{StaticResource ToolButton}}" ToolTip="Stop the running code">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Stop}}" Width="16" Height="16"/>
        </Button>
        <Button x:Name="ResetButton" AutomationProperties.Name="Reset" Style="{{StaticResource ToolButton}}" ToolTip="Reset: end the session and start a new one">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Restart}}" Width="16" Height="16"/>
        </Button>
        <Button x:Name="ClearButton" AutomationProperties.Name="Clear" Style="{{StaticResource ToolButton}}" ToolTip="Clear the transcript (the session keeps its values)">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.ClearWindowContent}}" Width="16" Height="16"/>
        </Button>
        <Border Width="1" Margin="4,3" Background="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarToolBarSeparatorBrushKey}}}}"/>
        <ToggleButton x:Name="VariablesToggle" AutomationProperties.Name="Values" Style="{{StaticResource ToolToggle}}" ToolTip="Show the session's values">
          <StackPanel Orientation="Horizontal">
            <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.LocalVariable}}" Width="16" Height="16"/>
            <TextBlock Text="Values" Margin="4,0,2,0" VerticalAlignment="Center"/>
          </StackPanel>
        </ToggleButton>
        <ToggleButton x:Name="DebugToggle" AutomationProperties.Name="Debug" Style="{{StaticResource ToolToggle}}" ToolTip="Attach the debugger to the session: breakpoints in scripts stop the code you send">
          <StackPanel Orientation="Horizontal">
            <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.DebugSelection}}" Width="16" Height="16"/>
            <TextBlock Text="Debug" Margin="4,0,2,0" VerticalAlignment="Center"/>
          </StackPanel>
        </ToggleButton>
        <ToggleButton x:Name="NotebookToggle" AutomationProperties.Name="Notebook" Style="{{StaticResource ToolToggle}}"
                      ToolTip="Notebook mode: Run again runs a cell in its place, and cells can run to here, move and be deleted">
          <StackPanel Orientation="Horizontal">
            <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.EditNotebook}}" Width="16" Height="16"/>
            <TextBlock Text="Notebook" Margin="4,0,2,0" VerticalAlignment="Center"/>
          </StackPanel>
        </ToggleButton>
        <Button x:Name="NewSessionButton" AutomationProperties.Name="New session" Style="{{StaticResource ToolButton}}"
                ToolTip="New session: another F# Interactive process, in its own window">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.NewWindow}}" Width="16" Height="16"/>
        </Button>
        <Button x:Name="MoreButton" AutomationProperties.Name="More" Style="{{StaticResource ToolButton}}" ToolTip="More">
          <TextBlock Text="&#x22EF;" FontSize="14" Margin="2,-3,2,0"/>
        </Button>
      </StackPanel>
      <Border x:Name="StatusPill" DockPanel.Dock="Right" CornerRadius="9" Padding="8,1,10,2" Margin="4,0" VerticalAlignment="Center"
              Background="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarMouseOverBackgroundBeginBrushKey}}}}">
        <StackPanel Orientation="Horizontal">
          <Ellipse x:Name="StatusDot" Width="8" Height="8" VerticalAlignment="Center" Margin="0,1,6,0"/>
          <TextBlock x:Name="StatusText" VerticalAlignment="Center" FontSize="11"/>
        </StackPanel>
      </Border>
    </DockPanel>
  </Border>

  <Grid Grid.Row="1">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width="*" MinWidth="120"/>
      <ColumnDefinition Width="Auto"/>
      <ColumnDefinition x:Name="ValuesColumn" Width="0"/>
    </Grid.ColumnDefinitions>
    <Border x:Name="TranscriptHost" Grid.Column="0" Background="{{DynamicResource fsi.Background}}"/>
    <!-- Find in the transcript (Ctrl+F). -->
    <Border x:Name="FindBar" Grid.Column="0" HorizontalAlignment="Right" VerticalAlignment="Top" Margin="0,6,24,0" Padding="6,4,4,4"
            Visibility="Collapsed" CornerRadius="4" BorderThickness="1"
            Background="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolWindowBackgroundBrushKey}}}}" BorderBrush="{{DynamicResource fsi.CellBorder}}">
      <Border.Effect><DropShadowEffect BlurRadius="8" ShadowDepth="1" Opacity="0.35"/></Border.Effect>
      <StackPanel Orientation="Horizontal">
        <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Search}}" Width="14" Height="14" Margin="0,0,6,0" VerticalAlignment="Center"/>
        <TextBox x:Name="FindBox" Width="200" VerticalAlignment="Center" Padding="2,1" AutomationProperties.Name="Find in the transcript"
                 Background="{{DynamicResource fsi.Background}}" Foreground="{{DynamicResource fsi.Foreground}}"
                 CaretBrush="{{DynamicResource fsi.Foreground}}" BorderBrush="{{DynamicResource fsi.CellBorder}}"/>
        <TextBlock x:Name="FindCount" MinWidth="72" Margin="8,0,4,0" VerticalAlignment="Center" FontSize="11" Foreground="{{DynamicResource fsi.Dim}}"/>
        <Button x:Name="FindPrevious" AutomationProperties.Name="Previous match" Style="{{StaticResource ToolButton}}" ToolTip="Previous match (Shift+Enter)">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.GlyphUp}}" Width="14" Height="14"/>
        </Button>
        <Button x:Name="FindNext" AutomationProperties.Name="Next match" Style="{{StaticResource ToolButton}}" ToolTip="Next match (Enter)">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.GlyphDown}}" Width="14" Height="14"/>
        </Button>
        <Button x:Name="FindClose" AutomationProperties.Name="Close find" Style="{{StaticResource ToolButton}}" ToolTip="Close (Esc)">
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Close}}" Width="12" Height="12"/>
        </Button>
      </StackPanel>
    </Border>
    <GridSplitter x:Name="ValuesSplitter" Grid.Column="1" Width="5" HorizontalAlignment="Stretch" Visibility="Collapsed"
                  Background="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolWindowBackgroundBrushKey}}}}"/>
    <DockPanel x:Name="ValuesPanel" Grid.Column="2" Visibility="Collapsed" Background="{{DynamicResource fsi.Background}}">
      <Border DockPanel.Dock="Top" Padding="8,4" BorderThickness="0,0,0,1" BorderBrush="{{DynamicResource fsi.CellBorder}}">
        <DockPanel>
          <Button x:Name="ValuesRefresh" AutomationProperties.Name="Refresh values" DockPanel.Dock="Right" Style="{{StaticResource ToolButton}}" ToolTip="Refresh">
            <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Refresh}}" Width="14" Height="14"/>
          </Button>
          <TextBlock Text="Values" FontWeight="SemiBold" VerticalAlignment="Center" Foreground="{{DynamicResource fsi.Foreground}}"/>
        </DockPanel>
      </Border>
      <ScrollViewer VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled" Padding="6,4">
        <ContentControl x:Name="ValuesList" Focusable="False"/>
      </ScrollViewer>
    </DockPanel>
  </Grid>

  <Border Grid.Row="2" x:Name="InputArea" BorderThickness="0,1,0,0" Background="{{DynamicResource fsi.Background}}"
          BorderBrush="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolWindowBorderBrushKey}}}}">
    <Grid>
    <Grid Margin="0,4,0,2">
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <Grid.RowDefinitions>
        <RowDefinition Height="Auto"/>
        <RowDefinition Height="*"/>
        <RowDefinition Height="Auto"/>
      </Grid.RowDefinitions>
      <!-- Notebook mode: the input box has the code of a cell, to run in its place. -->
      <Border x:Name="EditBanner" Grid.Row="0" Grid.ColumnSpan="3" Margin="28,0,8,4" Padding="8,2" CornerRadius="3" Visibility="Collapsed"
              BorderThickness="1" BorderBrush="{{DynamicResource fsi.Accent}}">
        <DockPanel>
          <Button x:Name="EditCancel" DockPanel.Dock="Right" Style="{{StaticResource Link}}" Content="Cancel" FontSize="11" VerticalAlignment="Center"
                  ToolTip="Stop editing the cell (Esc)"/>
          <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Edit}}" Width="14" Height="14" Margin="0,0,6,0" VerticalAlignment="Center"/>
          <TextBlock x:Name="EditText" FontSize="11" VerticalAlignment="Center" Foreground="{{DynamicResource fsi.Foreground}}" TextTrimming="CharacterEllipsis"/>
        </DockPanel>
      </Border>
      <TextBlock x:Name="Prompt" Grid.Row="1" Text="&#x276F;" Margin="10,1,6,0" VerticalAlignment="Top" FontWeight="Bold" Foreground="{{DynamicResource fsi.Accent}}"/>
      <ContentControl x:Name="EditorHost" Grid.Row="1" Grid.Column="1" Focusable="False"/>
      <Button x:Name="SendButton" AutomationProperties.Name="Send" Grid.Row="1" Grid.Column="2" Style="{{StaticResource ToolButton}}" Margin="4,0,6,0" VerticalAlignment="Top" ToolTip="Run the input (Ctrl+Enter runs it also when it is not complete)">
        <imaging:CrispImage Moniker="{{x:Static catalog:KnownMonikers.Run}}" Width="16" Height="16"/>
      </Button>
      <DockPanel Grid.Row="2" Grid.ColumnSpan="3" Margin="28,2,8,0">
        <TextBlock x:Name="Directory" DockPanel.Dock="Right" FontSize="11" Foreground="{{DynamicResource fsi.Dim}}" TextTrimming="CharacterEllipsis" MaxWidth="360" Margin="12,0,0,0"/>
        <TextBlock x:Name="Hints" FontSize="11" Foreground="{{DynamicResource fsi.Dim}}" TextTrimming="CharacterEllipsis"
                   Text="Enter run &#x00B7; Shift+Enter new line &#x00B7; Ctrl+Enter run anyway &#x00B7; &#x2191;&#x2193; history &#x00B7; Esc clear"/>
      </DockPanel>
    </Grid>
    <!-- The grip on the top edge: drag it to make the input box taller or shorter; double-click it to size the box to the code. -->
    <Thumb x:Name="InputGrip" Height="7" VerticalAlignment="Top" Cursor="SizeNS" AutomationProperties.Name="Resize the input box"
           ToolTip="Drag to resize the input box. Double-click: size it to the code.">
      <Thumb.Template>
        <ControlTemplate TargetType="Thumb">
          <Border Background="Transparent">
            <Rectangle x:Name="Bar" Width="40" Height="3" RadiusX="1.5" RadiusY="1.5" HorizontalAlignment="Center" VerticalAlignment="Center"
                       Fill="{{DynamicResource fsi.Dim}}" Opacity="0"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bar" Property="Opacity" Value="0.6"/></Trigger>
            <Trigger Property="IsDragging" Value="True"><Setter TargetName="Bar" Property="Opacity" Value="1"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Thumb.Template>
    </Thumb>
    </Grid>
  </Border>

  <!-- Files dragged over the window: what a drop does. -->
  <Border x:Name="DropOverlay" Grid.RowSpan="3" Visibility="Collapsed" IsHitTestVisible="False" Margin="4" CornerRadius="6"
          BorderThickness="2" BorderBrush="{{DynamicResource fsi.Accent}}">
    <Border.Background><SolidColorBrush Color="#000000" Opacity="0.3"/></Border.Background>
    <Border HorizontalAlignment="Center" VerticalAlignment="Center" Padding="18,12" CornerRadius="6" BorderThickness="1"
            BorderBrush="{{DynamicResource fsi.Accent}}" Background="{{DynamicResource fsi.Background}}">
      <TextBlock x:Name="DropText" FontSize="14" Foreground="{{DynamicResource fsi.Foreground}}" TextAlignment="Center"/>
    </Border>
  </Border>
</Grid>
"""

let private welcome (owner: FrameworkElement) =
    let panel = StackPanel(Margin = Thickness(4.0, 6.0, 0.0, 6.0))
    panel.Children.Add(TextBlock(Text = "F# Interactive", FontSize = 20.0, FontWeight = FontWeights.Light, Foreground = Palette.Foreground)) |> ignore

    panel.Children.Add(
        TextBlock(
            Text = "Run F# code and see the result at once. Values stay in the session until you reset it.",
            Foreground = Palette.Dim,
            Margin = Thickness(0.0, 2.0, 0.0, 10.0),
            TextWrapping = TextWrapping.Wrap
        )
    )
    |> ignore

    let grid = Grid()
    grid.ColumnDefinitions.Add(ColumnDefinition(Width = GridLength.Auto))
    grid.ColumnDefinitions.Add(ColumnDefinition(Width = GridLength(1.0, GridUnitType.Star)))

    let tips =
        [
            (if Settings.current.EnterRuns then
                 "Enter", "Run the input when it is complete. Shift+Enter adds a line; Ctrl+Enter runs it anyway."
             else
                 "Shift+Enter", "Run the input. Enter adds a line; Enter after a final ;; runs it too.")
            "Alt+Enter", "In an .fsx file: send the selection, or the declaration at the caret, and go to the next one."
            "Alt+'", "Send the current line."
            "↑ ↓", "Go through the inputs you ran before. Type the start first to find a match."
            "#r \"nuget: Name\"", "Reference a NuGet package. #load \"file.fsx\" runs a script."
            "Debug", "Attach the debugger: breakpoints in scripts stop the code you send."
        ]

    tips
    |> List.iteri (fun i (key, description) ->
        grid.RowDefinitions.Add(RowDefinition(Height = GridLength.Auto))

        let chip =
            Border(
                Background = Palette.ChipBackground,
                CornerRadius = CornerRadius 3.0,
                Padding = Thickness(6.0, 1.0, 6.0, 1.0),
                Margin = Thickness(0.0, 2.0, 10.0, 2.0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = TextBlock(Text = key, FontFamily = Palette.CodeFont, FontSize = 11.0, Foreground = Palette.Foreground)
            )

        let text = TextBlock(Text = description, Foreground = Palette.Dim, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center)
        Grid.SetRow(chip, i)
        Grid.SetRow(text, i)
        Grid.SetColumn(text, 1)
        grid.Children.Add chip |> ignore
        grid.Children.Add text |> ignore)

    panel.Children.Add grid |> ignore
    BlockUIContainer(panel, Margin = Thickness(0.0, 0.0, 0.0, 12.0))

[<AllowNullLiteral>]
type InteractiveControl(session: SessionManager, host: Host) as this =
    inherit UserControl()

    // The window can close while the session goes on: its handlers go with it (Close).
    let subscriptions = List<IDisposable>()
    let on (e: IObservable<'T>) (f: 'T -> unit) = subscriptions.Add(e.Subscribe f)

    let root = XamlReader.Parse(layout.Replace("{StaticResource ", "{DynamicResource ")) :?> Grid
    let find (name: string) = root.FindName name

    let runButton = find "RunButton" :?> Button
    let stopButton = find "StopButton" :?> Button
    let resetButton = find "ResetButton" :?> Button
    let clearButton = find "ClearButton" :?> Button
    let valuesToggle = find "VariablesToggle" :?> ToggleButton
    let debugToggle = find "DebugToggle" :?> ToggleButton
    let moreButton = find "MoreButton" :?> Button
    let newSessionButton = find "NewSessionButton" :?> Button
    let statusDot = find "StatusDot" :?> Shapes.Ellipse
    let statusText = find "StatusText" :?> TextBlock
    let statusPill = find "StatusPill" :?> Border
    let transcriptHost = find "TranscriptHost" :?> Border
    let valuesColumn = find "ValuesColumn" :?> ColumnDefinition
    let valuesSplitter = find "ValuesSplitter" :?> GridSplitter
    let valuesPanel = find "ValuesPanel" :?> DockPanel
    let valuesRefresh = find "ValuesRefresh" :?> Button
    let inputGrip = find "InputGrip" :?> Thumb
    let notebookToggle = find "NotebookToggle" :?> ToggleButton
    let editBanner = find "EditBanner" :?> Border
    let editText = find "EditText" :?> TextBlock
    let editCancel = find "EditCancel" :?> Button
    let findBar = find "FindBar" :?> Border
    let findBox = find "FindBox" :?> TextBox
    let findCount = find "FindCount" :?> TextBlock
    let findPrevious = find "FindPrevious" :?> Button
    let findNext = find "FindNext" :?> Button
    let findClose = find "FindClose" :?> Button
    let dropOverlay = find "DropOverlay" :?> Border
    let dropText = find "DropText" :?> TextBlock
    let valuesList = find "ValuesList" :?> ContentControl
    let editorHost = find "EditorHost" :?> ContentControl
    let sendButton = find "SendButton" :?> Button
    let directoryText = find "Directory" :?> TextBlock
    let hintsText = find "Hints" :?> TextBlock
    // The key hints that the line shows when the input has no error.
    let mutable hints = hintsText.Text

    let document =
        FlowDocument(
            PagePadding = Thickness(14.0, 10.0, 14.0, 10.0),
            Background = Palette.Background,
            Foreground = Palette.Foreground,
            FontFamily = FontFamily "Segoe UI",
            FontSize = 12.0,
            TextAlignment = TextAlignment.Left,
            IsHyphenationEnabled = false
        )

    let viewer =
        FlowDocumentScrollViewer(
            Document = document,
            IsToolBarVisible = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = true,
            SelectionBrush = SystemColors.HighlightBrush
        )

    /// Tells the session how many characters fit in the transcript, so FSI lays out values to
    /// fit and the transcript does not wrap its aligned lines.
    let updatePrintWidth () =
        let typeface = Typeface(Palette.CodeFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
        let sample = FormattedText("MMMMMMMMMM", Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, Palette.CodeSize, Brushes.Black, 1.0)
        let charWidth = sample.WidthIncludingTrailingWhitespace / 10.0
        // Cell border, padding, the scroll bar and a little room: a line that is one character too
        // long wraps its last item alone.
        let available = viewer.ActualWidth - 110.0

        if charWidth > 0.0 && available > 0.0 then
            let width = max 40 (min 300 (int (available / charWidth) - 2))

            if width <> session.PrintWidth then
                session.PrintWidth <- width
                session.SendPrintWidth()

    let views = Dictionary<Cell, CellView.CellView>(HashIdentity.Reference)
    // The cells belong to the session, which lives longer than this control: a view must stop
    // its subscriptions when it goes, or the cell keeps the view and the whole control.
    let viewSubscriptions = Dictionary<Cell, IDisposable list>(HashIdentity.Reference)

    let dropView (cell: Cell) =
        match viewSubscriptions.TryGetValue cell with
        | true, subscriptions ->
            for s in subscriptions do
                s.Dispose()

            viewSubscriptions.Remove cell |> ignore
        | _ -> ()

        views.Remove cell |> ignore

    let dropAllViews () =
        for cell in Seq.toArray views.Keys do
            dropView cell
    let mutable welcomeBlock: Block = null
    let mutable scroller: ScrollViewer = null
    let mutable stickToBottom = true
    // Tab and Shift+Tab go through the buttons of the cells: WPF's own Tab does not go into the
    // buttons of a FlowDocument, and in this window Tab comes as an editor command. From the
    // transcript, Tab goes to the first button in view, and Esc on a button goes back to the transcript.
    let cellButtons () =
        let rec ofVisual (o: DependencyObject) : Button seq =
            seq {
                match o with
                | :? Button as b when b.Focusable && b.IsEnabled && b.IsVisible -> yield b
                | _ -> ()

                for i in 0 .. VisualTreeHelper.GetChildrenCount o - 1 do
                    yield! ofVisual (VisualTreeHelper.GetChild(o, i))
            }

        let rec ofBlock (b: Block) : Button seq =
            seq {
                match b with
                | :? Section as s ->
                    for c in s.Blocks do
                        yield! ofBlock c
                | :? BlockUIContainer as c when not (isNull c.Child) -> yield! ofVisual c.Child
                | _ -> ()
            }

        [| for b in document.Blocks do
               yield! ofBlock b |]

    let inView (b: Button) =
        try
            let y = b.TranslatePoint(Point(0.0, 0.0), viewer).Y
            y >= 0.0 && y + b.ActualHeight <= viewer.ActualHeight
        with _ ->
            false

    /// Tab, Shift+Tab or Esc while the keyboard focus is in the transcript. True when it moved the focus.
    let transcriptKey (key: Key) (shift: bool) =
        let focused = Keyboard.FocusedElement

        if not viewer.IsKeyboardFocusWithin then
            false
        elif key = Key.Tab then
            let buttons = cellButtons ()

            let target: IInputElement option =
                match buttons |> Array.tryFindIndex (fun b -> obj.ReferenceEquals(b, focused)) with
                | Some i ->
                    let j = if shift then i - 1 else i + 1
                    if j >= 0 && j < buttons.Length then Some(buttons[j] :> IInputElement)
                    elif shift then Some(viewer :> IInputElement)
                    else None
                | None when obj.ReferenceEquals(focused, viewer) ->
                    let shown = buttons |> Array.filter inView
                    (if shift then Array.tryLast shown else Array.tryHead shown) |> Option.map (fun b -> b :> IInputElement)
                | None -> None

            match target with
            | Some t ->
                t.Focus() |> ignore

                match t with
                | :? Button as b -> b.BringIntoView()
                | _ -> ()

                true
            | None -> false
        elif key = Key.Escape && not shift then
            match focused with
            | :? Button as b when cellButtons () |> Array.exists (fun x -> obj.ReferenceEquals(x, b)) -> viewer.Focus()
            | _ -> false
        else
            false

    let finder = TranscriptFind.Finder(viewer, fun () -> scroller)
    let mutable input: InputEditor.InputEditor = null

    let connection () = session.Connection

    // Notebook mode: the cell whose code is in the input box, to run in its place.
    let mutable editing: Cell = null
    let mutable dividerBlock: Block = null

    let endEdit () =
        if not (isNull editing) then
            match views.TryGetValue editing with
            | true, v -> v.SetEditing false
            | _ -> ()

            editing <- null

        editBanner.Visibility <- Visibility.Collapsed

    let startEdit (cell: Cell) =
        endEdit ()
        editing <- cell

        match views.TryGetValue cell with
        | true, v -> v.SetEditing true
        | _ -> ()

        editText.Text <- $"Editing cell [{cell.Number}]. {InputEditor.runKey ()} runs it in its place."
        editBanner.Visibility <- Visibility.Visible
        input.SetText cell.Code
        input.Focus()

    /// A cell's link to its source for a new run: a restored cell's source can have changed since.
    /// Another cell has the same Origin, so its lines follow the edits of the file for both.
    let originOf (c: Cell) =
        if c.Restored then TranscriptCells.currentOrigin c else c.Origin

    /// The rows of a value of the session process `generation`. A handle of an earlier process is
    /// another value now.
    let expandIn (generation: int) (handle: int) : Task<ValueInfo[]> =
        match connection () with
        | Some c when session.Generation = generation -> c.Expand handle
        | _ -> Task.FromException<ValueInfo[]>(ValueTree.EarlierSessionException())

    /// For the values that the session process has now.
    let valueServices () : ValueTree.Services =
        {
            Expand = expandIn session.Generation
            Insert = fun text -> if not (isNull input) then input.Insert text
        }

    let services: CellView.Services =
        {
            Rerun =
                fun cell ->
                    if session.Notebook then session.RunInPlace(cell, cell.Code, originOf cell) |> ignore
                    else session.Execute(cell.Code, originOf cell, false) |> ignore
            Notebook = fun () -> session.Notebook
            RunToHere =
                fun cell restart ->
                    if not restart || Controls.confirmReset session then
                        session.RunToHere(cell, restart, originOf)
            EditCell =
                fun cell ->
                    if session.Notebook && cell.State.IsFinished then
                        startEdit cell
                    elif not (isNull input) then
                        input.SetText cell.Code
                        input.Focus()
            Delete = fun cell -> session.Delete cell
            Move = fun cell delta -> session.Move(cell, delta)
            Edit =
                fun code ->
                    if not (isNull input) then
                        input.SetText code
                        input.Focus()
            Navigate = Controls.openDocumentAt
            // Only when the focus is in the window already (code from the input box). Code from an
            // editor does not take the focus from the editor: a click on the box gives it the focus.
            InputFocus = fun () -> root.IsKeyboardFocusWithin
            ProvideInput = fun cell text -> session.ProvideInput(cell, text)
            Interrupt = fun () -> session.Interrupt()
            Reset = fun () -> session.Reset()
            Values = valueServices ()
            Table =
                fun handle ->
                    match connection () with
                    | Some c -> c.Table handle
                    | None -> Task.FromResult Unchecked.defaultof<TableResult>
            Chart =
                fun handle ->
                    match connection () with
                    | Some c -> c.Chart handle
                    | None -> Task.FromResult Unchecked.defaultof<ChartResult>
            Image =
                fun handle ->
                    match connection () with
                    | Some c -> c.Image handle
                    | None -> Task.FromResult Unchecked.defaultof<ImageResult>
            OpenText = Controls.openText
            StyleOwner = root
        }

    /// The services of one cell. Values that the user opens are kept in the cell, for the saved
    /// transcript. A restored cell gets them from there, and so does a cell that ran before a reset.
    let servicesFor (cell: Cell) : CellView.Services =
        let keep (store: Dictionary<int, 'T>) (fetch: int -> Task<'T>) (handle: int) : Task<'T> =
            if not (session.HasValuesOf cell) then
                match store.TryGetValue handle with
                | true, v -> Task.FromResult v
                | _ -> Task.FromException<'T>(ValueTree.EarlierSessionException())
            else
                (fetch handle).ContinueWith(
                    (fun (t: Task<'T>) ->
                        if t.Status = TaskStatus.RanToCompletion && not (isNull (box t.Result)) then
                            store[handle] <- t.Result

                            match TranscriptStore.For session with
                            | null -> ()
                            | store -> store.ScheduleSave()

                        t.Result),
                    TaskScheduler.FromCurrentSynchronizationContext()
                )

        { services with
            Values = { services.Values with Expand = keep cell.Children (fun handle -> expandIn session.Generation handle) }
            Table = keep cell.Tables services.Table
            Chart = keep cell.Charts services.Chart
            Image = keep cell.Images services.Image }

    /// Below the cells of the saved transcript: when they ran, and what to do with them.
    let restoredDivider (count: int) =
        let panel = WrapPanel(Margin = Thickness(0.0, 0.0, 0.0, 4.0))
        let saved = match TranscriptStore.For session with null -> DateTime.Now | s -> s.RestoredFrom
        let cells = if count = 1 then "1 cell" else $"{count} cells"
        panel.Children.Add(Controls.crisp KnownMonikers.History 14.0) |> ignore

        panel.Children.Add(
            TextBlock(
                Text = $"The transcript saved {Echo.savedAt DateTime.Now saved} ({cells}). Its values are not in the session.",
                Foreground = Palette.Dim,
                FontSize = 11.0,
                Margin = Thickness(6.0, 0.0, 0.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            )
        )
        |> ignore

        let link (text: string) (tip: string) (onClick: unit -> unit) =
            let b = Button(Content = text, ToolTip = tip, Style = Controls.style root "Link", FontSize = 11.0, Margin = Thickness(10.0, 0.0, 0.0, 0.0), VerticalAlignment = VerticalAlignment.Center)
            b.Click.Add(fun _ -> onClick ())
            panel.Children.Add b |> ignore

        link "Run all again" "Run the code of these cells again, in order, to make their values" (fun () -> session.RunRestoredAgain TranscriptCells.currentOrigin)
        link "Remove" "Remove these cells from the transcript" (fun () -> session.RemoveRestored())

        BlockUIContainer(
            Border(Child = panel, BorderThickness = Thickness(0.0, 0.0, 0.0, 1.0), BorderBrush = Palette.CellBorder, Padding = Thickness(0.0, 0.0, 0.0, 6.0)),
            Margin = Thickness(0.0, 0.0, 0.0, 14.0)
        )

    let scrollToEnd () =
        if not (isNull scroller) then
            scroller.ScrollToEnd()

    // The number of the newest request for the values. The host reads the values of each request
    // on a thread of its own, so the replies can come in any order: only the newest one shows.
    let mutable valuesRequest = 0
    let mutable valuesRefreshPending = false

    let refreshValuesNow () =
        valuesRefreshPending <- false

        if valuesPanel.Visibility = Visibility.Visible then
            valuesRequest <- valuesRequest + 1
            let request = valuesRequest

            match connection () with
            | Some c ->
                let values = valueServices ()

                c.Variables().ContinueWith(
                    (fun (t: Task<ValueInfo[]>) ->
                        if request = valuesRequest then
                            if t.IsFaulted || t.IsCanceled then
                                valuesList.Content <- Controls.text "Cannot read the values now." Palette.Error
                            elif t.Result.Length = 0 then
                                valuesList.Content <- Controls.text "No values yet." Palette.Dim
                            else
                                valuesList.Content <- ValueTree.create values t.Result),
                    TaskScheduler.FromCurrentSynchronizationContext()
                )
                |> ignore
            | None -> valuesList.Content <- Controls.text "The session is not running." Palette.Dim

    /// Refreshes the values after the current work of the UI thread. A cell that ends raises more
    /// than one event (the cell completed, the session is ready): they give one request.
    let refreshValues () =
        if not valuesRefreshPending then
            valuesRefreshPending <- true
            root.Dispatcher.BeginInvoke(DispatcherPriority.Background, Action refreshValuesNow) |> ignore

    let updateStatus () =
        let info = session.Info

        let details =
            match info with
            | Some i -> $" · {i.runtime} · F# {i.languageVersion}"
            | None -> ""

        let color, label =
            match session.State with
            | Stopped -> Palette.Dim :> Brush, "Not running"
            | Starting -> Palette.Warning :> Brush, "Starting…"
            | Ready -> Palette.Success :> Brush, "Ready" + details
            | Busy when host.IsPausedInDebugger session -> Palette.Warning :> Brush, "Paused in the debugger" + details
            | Busy ->
                let elapsed =
                    match session.Running with
                    | null -> ""
                    | cell -> " " + Echo.elapsed cell.ElapsedMilliseconds

                Palette.Accent :> Brush, "Running" + elapsed + details

        statusDot.Fill <- color
        statusText.Text <- label
        stopButton.IsEnabled <- session.State = Busy
        resetButton.IsEnabled <- session.State <> Starting

        statusPill.ToolTip <-
            match info with
            | Some i ->
                let language = session.LanguageNote |> Option.defaultValue ("F# " + i.languageVersion)

                String.Join(
                    Environment.NewLine,
                    [
                        $"{i.runtime} ({i.architecture}), process {i.processId}"
                        $"{language}, compiler {i.compilerVersion}"
                        $"Folder: {session.WorkingDirectory}"
                        (if session.IsDebuggable then "Debug information on, optimizations off" else "Optimized, no debug information")
                    ]
                )
            | None -> "F# Interactive"

        match session.WorkingDirectory with
        | null -> directoryText.Text <- ""
        | d ->
            directoryText.Text <- d
            directoryText.ToolTip <- "The session's current folder"

    let addNotice (n: Notice) =
        let p = Paragraph(Margin = Thickness(0.0, 0.0, 0.0, 12.0), FontSize = 11.0)

        let brush: Brush =
            match n.Kind with
            | Info -> Palette.Dim
            | Warning -> Palette.Warning
            | Error -> Palette.Error

        p.Foreground <- brush

        let moniker =
            match n.Kind with
            | Info -> KnownMonikers.StatusInformation
            | Warning -> KnownMonikers.StatusWarning
            | Error -> KnownMonikers.StatusError

        p.Inlines.Add(InlineUIContainer(Controls.crisp moniker 12.0, BaselineAlignment = BaselineAlignment.Center))
        p.Inlines.Add(Run(" " + n.Text))

        match n.Link with
        | Some link ->
            let b = Button(Content = link.Text, ToolTip = link.Tip, Style = Controls.style root "Link", FontSize = 11.0, Margin = Thickness(10.0, 0.0, 0.0, 0.0))

            b.Click.Add(fun _ ->
                link.Run()
                // The link works one time: after the click it goes away.
                b.Visibility <- Visibility.Collapsed)

            p.Inlines.Add(InlineUIContainer(b, BaselineAlignment = BaselineAlignment.Center))
        | None -> ()

        document.Blocks.Add p

        if not (String.IsNullOrWhiteSpace n.Detail) then
            let details =
                TextBox(
                    Text = n.Detail,
                    IsReadOnly = true,
                    BorderThickness = Thickness 0.0,
                    Background = Brushes.Transparent,
                    Foreground = brush,
                    FontFamily = Palette.CodeFont,
                    FontSize = Palette.CodeSize - 1.0,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 240.0,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                )

            p.Margin <- Thickness(0.0)
            document.Blocks.Add(BlockUIContainer(details, Margin = Thickness(16.0, 2.0, 0.0, 12.0)))

        if stickToBottom then scrollToEnd ()

    let createView (cell: Cell) =
        dropView cell
        let view = CellView.CellView(cell, servicesFor cell)
        views[cell] <- view

        let changed =
            cell.Changed.Subscribe(fun () ->
                view.Update()
                if stickToBottom then scrollToEnd ())

        let output = cell.OutputArrived.Subscribe(fun () -> view.UpdateOutput())
        // The link to the code shows the lines of now: an edit above the code moves them.
        let moved =
            match cell.Origin with
            | null -> []
            | origin -> [ origin.Moved.Subscribe(fun () -> view.UpdateOrigin()) ]

        viewSubscriptions[cell] <- [ changed; output ] @ moved
        view

    /// Notebook mode: the stale mark on each cell that a cell above it ran after.
    let refreshStale () =
        let all = session.Cells |> Array.ofSeq

        let runs =
            // Only cells that ran count: not queued, running, cancelled or restored ones.
            all
            |> Array.map (fun c ->
                if c.Restored || String.IsNullOrEmpty c.Code || (c.State <> Succeeded && c.State <> Failed) then -1 else c.Number)

        let marks = Notebook.stale runs

        all
        |> Array.iteri (fun i c ->
            match views.TryGetValue c with
            | true, v -> v.SetStale(session.Notebook && marks[i])
            | _ -> ())

    let addCell (cell: Cell) =
        if not (isNull welcomeBlock) then
            document.Blocks.Remove welcomeBlock |> ignore
            welcomeBlock <- null

        let view = createView cell
        document.Blocks.Add view.Block
        stickToBottom <- true
        scrollToEnd ()

    let rebuild () =
        endEdit ()
        document.Blocks.Clear()
        dropAllViews ()
        welcomeBlock <- null
        dividerBlock <- null

        let restored = session.Cells |> Seq.filter _.Restored |> Seq.length
        let mutable added = 0

        for cell in session.Cells do
            addCell cell

            if cell.Restored then
                added <- added + 1

                if added = restored then
                    dividerBlock <- restoredDivider restored
                    document.Blocks.Add dividerBlock

        if session.Cells.Count = 0 then
            welcomeBlock <- welcome root
            document.Blocks.Add welcomeBlock

        refreshStale ()

    let copyTranscript () =
        let sb = StringBuilder()

        for cell in session.Cells do
            if not (String.IsNullOrEmpty cell.Code) then
                for line in cell.Code.Replace("\r\n", "\n").Split('\n') do
                    sb.Append("> ").AppendLine(line) |> ignore

            if not cell.Output.IsEmpty then
                sb.AppendLine(cell.Output.PlainText.TrimEnd()) |> ignore

            match cell.Result with
            | Some r when not (String.IsNullOrWhiteSpace r.echo) -> sb.AppendLine(r.echo.TrimEnd()) |> ignore
            | _ -> ()

            sb.AppendLine() |> ignore

        Controls.copyToClipboard (sb.ToString())

    /// Writes a saved transcript. A file that cannot be written (read-only, open in another
    /// program) gets a message. True when the file has the transcript.
    let save (path: string) (text: string) =
        try
            File.WriteAllText(path, text)
            session.MarkSaved()
            true
        with e ->
            Log.exn "save" e
            Controls.showError $"Cannot save {path}.{Environment.NewLine}{Environment.NewLine}{e.Message}"
            false

    let saveAsScript () =
        let dialog = Microsoft.Win32.SaveFileDialog(Filter = "F# script (*.fsx)|*.fsx", FileName = "Session.fsx", DefaultExt = ".fsx")

        match session.WorkingDirectory with
        | null -> ()
        | d -> dialog.InitialDirectory <- d

        if dialog.ShowDialog() = Nullable true then
            let sb = StringBuilder()
            let stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            sb.AppendLine($"// F# Interactive session, {stamp}: the code that ran without errors.") |> ignore

            for cell in session.Cells do
                if cell.State = Succeeded && not (String.IsNullOrWhiteSpace cell.Code) then
                    sb.AppendLine() |> ignore

                    match cell.Origin with
                    | null -> ()
                    | o -> sb.AppendLine($"// {Echo.origin o.Path o.FirstLine o.LastLine}") |> ignore

                    sb.AppendLine(cell.Code.TrimEnd()) |> ignore

            match save dialog.FileName (sb.ToString()) with
            | true -> Controls.openDocumentAt dialog.FileName 1 0
            | false -> ()

    /// The transcript as a notebook (.ipynb) for Polyglot Notebooks or Jupyter, with the outputs.
    let saveAsNotebook () =
        let dialog = Microsoft.Win32.SaveFileDialog(Filter = "Notebook (*.ipynb)|*.ipynb", FileName = "Session.ipynb", DefaultExt = ".ipynb")

        match session.WorkingDirectory with
        | null -> ()
        | d -> dialog.InitialDirectory <- d

        if dialog.ShowDialog() = Nullable true then
            let cells =
                [ for cell in session.Cells do
                      if cell.State.IsFinished && not (String.IsNullOrWhiteSpace cell.Code) && (Submission.localDirective cell.Code).IsNone then
                          let result, error =
                              match cell.Result with
                              | None -> "", (if cell.State = Cancelled then Some("Cancelled", "The code did not finish.") else None)
                              | Some r ->
                                  let echo = Echo.split r.echo |> List.map _.Text |> String.concat Environment.NewLine

                                  let error =
                                      if not (isNull (box r.error)) then
                                          Some(r.error.typeName, r.error.message)
                                      else
                                          (if isNull r.diagnostics then [||] else r.diagnostics)
                                          |> Array.tryFind (fun d -> d.severity = Severity.Error)
                                          |> Option.map (fun d -> $"FS{d.code:D4}", d.message)

                                  echo, error

                          { Notebook.Number = cell.Number
                            Notebook.Code = cell.Code
                            Notebook.Origin = (match cell.Origin with null -> null | o -> Echo.origin o.Path o.FirstLine o.LastLine)
                            Notebook.Output = cell.Output.PlainText
                            Notebook.Result = result
                            Notebook.Error = error } ]

            let stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            save dialog.FileName (Notebook.write $"F# Interactive session, {stamp}" cells) |> ignore

    /// The toolbar's ⋯ menu (VsMenu.Ids.ToolbarMenu in FSharpInteractive.vsct).
    let moreMenu () =
        VsMenu.showBelow VsMenu.Ids.ToolbarMenu moreButton [
            VsMenu.item VsMenu.Ids.SaveAsScript saveAsScript
            VsMenu.item VsMenu.Ids.SaveAsNotebook saveAsNotebook
            VsMenu.item VsMenu.Ids.CopyTranscript copyTranscript
            VsMenu.item VsMenu.Ids.ResetWithDebugging (fun () -> if Controls.confirmReset session then session.Reset(true))
            VsMenu.item VsMenu.Ids.NewSessionHere host.NewSession
            VsMenu.item VsMenu.Ids.RenameSession (fun () -> host.EditSession session)
            // The first session stays.
            VsMenu.item VsMenu.Ids.CloseSession (fun () -> host.CloseSession session) |> VsMenu.visible (session.Id <> 0)
            VsMenu.item VsMenu.Ids.OpenSettings host.OpenSettings
            VsMenu.item VsMenu.Ids.OpenLog (fun () -> Controls.openDocumentAt Log.path 1 0)
        ]

    /// The transcript's menu: Copy, Select All and Find are the standard commands, with their keys.
    let transcriptItems () =
        let selected = not (isNull viewer.Selection) && not viewer.Selection.IsEmpty

        [
            VsMenu.standard Microsoft.VisualStudio.VSConstants.VSStd97CmdID.Copy (fun () -> ApplicationCommands.Copy.Execute(null, viewer)) |> VsMenu.enabled selected
            VsMenu.standard Microsoft.VisualStudio.VSConstants.VSStd97CmdID.SelectAll (fun () -> ApplicationCommands.SelectAll.Execute(null, viewer))
            VsMenu.standard Microsoft.VisualStudio.VSConstants.VSStd97CmdID.Find (fun () -> this.ShowFind())
            VsMenu.item VsMenu.Ids.CopyTranscript copyTranscript
            VsMenu.item VsMenu.Ids.ClearTranscript (fun () -> if Controls.confirmClear session then session.Clear())
        ]

    let showValues (show: bool) =
        valuesPanel.Visibility <- (if show then Visibility.Visible else Visibility.Collapsed)
        valuesSplitter.Visibility <- valuesPanel.Visibility
        valuesColumn.Width <- (if show then GridLength(280.0) else GridLength(0.0))
        if show then refreshValues ()

    let timer = DispatcherTimer(Interval = TimeSpan.FromMilliseconds 250.0)

    do
        root.Resources.MergedDictionaries.Add(Controls.createResources ())
        this.Content <- root
        this.Focusable <- false
        transcriptHost.Child <- viewer
        VsMenu.attachAt VsMenu.Ids.TranscriptMenu viewer (fun () -> TranscriptFind.selectionPoint viewer) transcriptItems

        // A step of a pipeline (`|> List.sum`) continues the last result.
        input <-
            InputEditor.InputEditor(session, fun code ->
                match editing with
                | null -> session.Execute(Submission.pipelineStep code, null, false) |> ignore
                | cell ->
                    endEdit ()
                    // Changed code is not the source's lines any more.
                    let origin = if code = cell.Code then originOf cell else null

                    if isNull (session.RunInPlace(cell, code, origin)) then
                        session.Execute(code, null, false) |> ignore)

        input.Escaped.Add(fun () -> endEdit ())

        editCancel.Click.Add(fun _ ->
            endEdit ()
            input.SetText "")
        editorHost.Content <- input.Control

        // The input box grows with the code up to half of the window. The grip on its top edge pins a
        // taller (or shorter) minimum; a double-click on it goes back to the code's size.
        root.SizeChanged.Add(fun _ -> input.AvailableLines <- int (root.ActualHeight * 0.5 / input.LineHeight))
        let mutable dragLines = 0.0
        inputGrip.DragStarted.Add(fun _ -> dragLines <- float input.CurrentLines)

        inputGrip.DragDelta.Add(fun e ->
            dragLines <- dragLines - e.VerticalChange / input.LineHeight
            // The transcript keeps some room.
            let most = max 3 (int ((root.ActualHeight - 140.0) / input.LineHeight))
            input.PinnedLines <- max 1 (min most (int (Math.Round dragLines))))

        inputGrip.MouseDoubleClick.Add(fun _ -> input.PinnedLines <- 0)

        // The hint line says what is wrong with the input, until it is right.
        input.ErrorsChanged.Add(fun summary ->
            match summary with
            | Some text ->
                hintsText.Text <- text
                hintsText.ToolTip <- text
                hintsText.Foreground <- Palette.Error
            | None ->
                hintsText.Text <- hints
                hintsText.ToolTip <- null
                hintsText.SetResourceReference(TextBlock.ForegroundProperty, "fsi.Dim"))

        // The texts that name the keys follow the setting "Enter runs complete input".
        let showKeys () =
            let runKey = InputEditor.runKey ()
            runButton.ToolTip <- $"Run the input ({runKey})"
            sendButton.ToolTip <- $"Run ({runKey}; Ctrl+Enter runs unfinished code)"

            if hintsText.Text = hints then
                hintsText.Text <- InputEditor.hintText ()

            hints <- InputEditor.hintText ()
            input.RefreshKeyTexts()

        showKeys ()
        on Settings.Changed (fun _ -> this.Dispatcher.BeginInvoke(Action(fun () -> try showKeys () with e -> Log.exn "key texts" e)) |> ignore)

        // Find in the transcript: the matches change as you type.
        let findTimer = DispatcherTimer(Interval = TimeSpan.FromMilliseconds 120.0)

        findTimer.Tick.Add(fun _ ->
            findTimer.Stop()
            try finder.Search findBox.Text with e -> Log.exn "find" e)

        findBox.TextChanged.Add(fun _ ->
            findTimer.Stop()
            findTimer.Start())

        finder.Changed.Add(fun () ->
            findCount.Text <- finder.Status

            if finder.Status = "No results" then
                findCount.Foreground <- Palette.Error
            else
                findCount.SetResourceReference(TextBlock.ForegroundProperty, "fsi.Dim"))

        let move forward = try finder.Move forward with e -> Log.exn "find" e
        findNext.Click.Add(fun _ -> move true)
        findPrevious.Click.Add(fun _ -> move false)
        findClose.Click.Add(fun _ -> this.CloseFind())

        findBox.PreviewKeyDown.Add(fun e ->
            match e.Key with
            | Key.Enter
            | Key.F3 ->
                findTimer.Stop()
                if findBox.Text <> finder.Query then finder.Search findBox.Text else move (not (Keyboard.Modifiers.HasFlag ModifierKeys.Shift))
                e.Handled <- true
            | Key.Escape ->
                this.CloseFind()
                e.Handled <- true
            | _ -> ())

        viewer.SizeChanged.Add(fun _ -> finder.Redraw())

        // Files dropped on the window: a script is loaded, an assembly referenced, a project
        // loaded; another file becomes its path. The text goes in the input box, to run or change.
        let droppedFiles (data: IDataObject) =
            try
                if data.GetDataPresent DataFormats.FileDrop then
                    match data.GetData DataFormats.FileDrop with
                    | :? (string[]) as files -> files
                    | _ -> [||]
                else
                    [| for format in [ "CF_VSSTGPROJECTITEMS"; "CF_VSREFPROJECTITEMS" ] do
                           if data.GetDataPresent format then
                               match data.GetData format with
                               | :? IO.MemoryStream as m -> yield! Drop.projectItems (m.ToArray())
                               | _ -> () |]
            with e ->
                Log.exn "drop" e
                [||]

        let dragOver (e: DragEventArgs) =
            match droppedFiles e.Data with
            | [||] -> dropOverlay.Visibility <- Visibility.Collapsed
            | files ->
                dropText.Text <- Drop.describe files
                dropOverlay.Visibility <- Visibility.Visible
                e.Effects <- DragDropEffects.Copy
                e.Handled <- true

        root.AllowDrop <- true
        root.PreviewDragEnter.Add dragOver
        root.PreviewDragOver.Add dragOver

        root.PreviewDragLeave.Add(fun e ->
            let p = e.GetPosition root
            if p.X <= 0.0 || p.Y <= 0.0 || p.X >= root.ActualWidth || p.Y >= root.ActualHeight then
                dropOverlay.Visibility <- Visibility.Collapsed)

        root.PreviewDrop.Add(fun e ->
            dropOverlay.Visibility <- Visibility.Collapsed

            match droppedFiles e.Data with
            | [||] -> ()
            | files ->
                e.Handled <- true

                try
                    let projects, text = Drop.plan files

                    if not (isNull text) then
                        if String.IsNullOrWhiteSpace input.Text then input.SetText text
                        else input.Insert(if input.Text.EndsWith "\n" then text else "\n" + text)

                        input.Focus()

                    for p in projects do
                        host.LoadProject session p
                with ex ->
                    Log.exn "drop" ex)

        runButton.Click.Add(fun _ -> input.Submit())
        newSessionButton.Click.Add(fun _ -> host.NewSession())
        sendButton.Click.Add(fun _ -> input.Submit())
        stopButton.Click.Add(fun _ -> session.Interrupt())
        resetButton.Click.Add(fun _ -> if Controls.confirmReset session then session.Reset())
        clearButton.Click.Add(fun _ -> if Controls.confirmClear session then session.Clear())
        moreButton.Click.Add(fun _ -> moreMenu ())
        valuesToggle.Checked.Add(fun _ -> showValues true)
        valuesToggle.Unchecked.Add(fun _ -> showValues false)
        valuesRefresh.Click.Add(fun _ -> refreshValues ())

        debugToggle.Click.Add(fun _ ->
            if debugToggle.IsChecked = Nullable true then host.AttachDebugger session else host.DetachDebugger session
            debugToggle.IsChecked <- Nullable(host.IsDebuggerAttached session))

        viewer.Loaded.Add(fun _ ->
            if isNull scroller then
                match viewer.Template.FindName("PART_ContentHost", viewer) with
                | :? ScrollViewer as s ->
                    scroller <- s

                    s.ScrollChanged.Add(fun e ->
                        if e.ExtentHeightChange = 0.0 then
                            stickToBottom <- s.VerticalOffset >= s.ScrollableHeight - 4.0
                        elif stickToBottom then
                            s.ScrollToEnd()

                        finder.Redraw())
                | _ -> ())

        // Typing in the transcript types in the input box. A text box in the transcript (the box
        // for the program's input) keeps its own typing.
        viewer.PreviewTextInput.Add(fun e ->
            if not (e.OriginalSource :? TextBoxBase)
               && not (String.IsNullOrEmpty e.Text) && not (Char.IsControl e.Text[0]) then
                e.Handled <- true
                input.Insert e.Text)

        on session.CellAdded addCell
        on session.Cleared (fun () -> rebuild ())

        // Notebook mode: a cell that runs again takes the old one's place.
        on session.CellReplaced (fun (old, fresh) ->
            if obj.ReferenceEquals(old, editing) then
                endEdit ()

            match views.TryGetValue old with
            | true, v ->
                let view = createView fresh
                document.Blocks.InsertBefore(v.Block, view.Block)
                document.Blocks.Remove v.Block |> ignore
                dropView old
            | _ -> addCell fresh

            // The divider says the restored cells have no values: gone with the last of them.
            if not (isNull dividerBlock) && not (session.Cells |> Seq.exists _.Restored) then
                document.Blocks.Remove dividerBlock |> ignore
                dividerBlock <- null

            refreshStale ())

        on session.CellRemoved (fun cell ->
            if obj.ReferenceEquals(cell, editing) then
                endEdit ()

            match views.TryGetValue cell with
            | true, v ->
                document.Blocks.Remove v.Block |> ignore
                dropView cell
            | _ -> ()

            if session.Cells.Count = 0 then rebuild () else refreshStale ())

        on session.CellMoved (fun (cell, other, down) ->
            match views.TryGetValue cell, views.TryGetValue other with
            | (true, v), (true, o) ->
                document.Blocks.Remove v.Block |> ignore

                if down then document.Blocks.InsertAfter(o.Block, v.Block)
                else document.Blocks.InsertBefore(o.Block, v.Block)
            | _ -> rebuild ()

            refreshStale ())

        notebookToggle.IsChecked <- Nullable session.Notebook
        // Checked, not Click: UI Automation (screen readers) toggles it without a click.
        notebookToggle.Checked.Add(fun _ -> session.Notebook <- true)
        notebookToggle.Unchecked.Add(fun _ -> session.Notebook <- false)

        on session.NotebookChanged (fun () ->
            notebookToggle.IsChecked <- Nullable session.Notebook

            if not session.Notebook then
                endEdit ()

            refreshStale ())
        on session.NoticeAdded addNotice
        // A cell from the saved transcript runs with the current lines of its source.
        session.OriginForRun <- Func<Cell, Origin>(originOf)

        on session.StateChanged (fun _ ->
            updateStatus ()

            if session.State = Ready then
                refreshValues ())

        on session.CellCompleted (fun _ ->
            refreshStale ()
            refreshValues ()
            // New bindings: an error about a name that did not exist can be gone.
            input.Recheck())

        viewer.SizeChanged.Add(fun _ -> updatePrintWidth ())

        timer.Tick.Add(fun _ ->
            if session.State = Busy then
                updateStatus ()

                match session.Running with
                | null -> ()
                | cell ->
                    match views.TryGetValue cell with
                    | true, view -> view.Tick()
                    | _ -> ()

            let attached = host.IsDebuggerAttached session

            if debugToggle.IsChecked <> Nullable attached then
                debugToggle.IsChecked <- Nullable attached)

        timer.Start()

        on Palette.Changed (fun () ->
            ImageThemingUtilities.SetImageBackgroundColor(root, Palette.Background.Color)
            Palette.applyText root
            document.Background <- Palette.Background)

        ImageThemingUtilities.SetImageBackgroundColor(root, Palette.Background.Color)
        Palette.applyText root

        // Bold, italic and weights are not brushes: the views make their runs again.
        on Palette.FormatsChanged (fun () ->
            for view in views.Values do
                view.Reformat())
        rebuild ()
        updateStatus ()

    member _.Input = input
    member _.Viewer = viewer

    /// The keyboard focus is in the transcript (not in the input box, and not in a cell's box for
    /// the program's input).
    member _.TranscriptHasFocus = viewer.IsKeyboardFocusWithin && not (views.Values |> Seq.exists _.InputHasFocus)

    /// The keyboard focus is in a cell's box for the program's input.
    member _.ProgramInputHasFocus = views.Values |> Seq.exists _.InputHasFocus

    /// Enter or Esc in a cell's box for the program's input.
    member _.ProgramInputKey(key: Key) =
        views.Values |> Seq.tryFind _.InputHasFocus |> Option.iter (fun v -> v.InputKey key)

    /// Tab, Shift+Tab or Esc in the transcript (they come as editor commands: ToolWindow): the
    /// buttons of the cells. True when the key moved the focus.
    member _.TranscriptKey(key: Key, shift: bool) = transcriptKey key shift

    /// A button of a cell has the keyboard focus.
    member _.CellButtonHasFocus =
        match Keyboard.FocusedElement with
        | :? Button as b -> cellButtons () |> Array.exists (fun x -> obj.ReferenceEquals(x, b))
        | _ -> false

    member _.FocusInput() = if not (isNull input) then input.Focus()

    /// Open the find bar, with the selected text of the transcript when it is one line.
    member _.ShowFind() =
        findBar.Visibility <- Visibility.Visible
        let selected = viewer.Selection

        if not (isNull selected) && not selected.IsEmpty then
            let text = selected.Text.Trim()
            if text.Length > 0 && not (text.Contains "\n") then findBox.Text <- text

        findBox.Focus() |> ignore
        findBox.SelectAll()

        if findBox.Text.Length > 0 then
            finder.Search findBox.Text

    member _.FindIsOpen = findBar.Visibility = Visibility.Visible
    member _.FindHasFocus = findBox.IsKeyboardFocusWithin

    member _.FindNext(forward: bool) =
        if findBar.Visibility = Visibility.Visible then
            try finder.Move forward with e -> Log.exn "find" e

    member _.CloseFind() =
        findBar.Visibility <- Visibility.Collapsed
        finder.Clear()
        if not (isNull input) then input.Focus()

    /// Scrolls to the cell, and highlights it for a moment: a click on its result in an editor.
    member _.Reveal(cell: Cell) =
        match views.TryGetValue cell with
        | true, view ->
            stickToBottom <- false
            view.Block.BringIntoView()
            view.Flash()
        | _ -> ()

    /// Runs code as if it were typed in the input.
    member _.Run(code: string) =
        if isNull input then session.Execute(code, null, false) |> ignore else input.Run code

    member _.Close() =
        timer.Stop()

        for s in subscriptions do
            s.Dispose()

        subscriptions.Clear()
        dropAllViews ()

        if not (isNull input) then
            input.Close()
