/// Shared styles (XAML parsed at run time: no XAML compiler for F#) and small building blocks.
module FSharp.Interactive.Ui.Controls

open System
open System.IO
open System.Windows
open System.Windows.Controls
open System.Windows.Controls.Primitives
open System.Windows.Documents
open System.Windows.Input
open System.Windows.Markup
open System.Windows.Media

open Microsoft.VisualStudio
open Microsoft.VisualStudio.Imaging
open Microsoft.VisualStudio.Imaging.Interop
open Microsoft.VisualStudio.Shell
open Microsoft.VisualStudio.TextManager.Interop

open FSharp.Interactive
open FSharp.Interactive.Logic

let xmlns =
    """xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
       xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
       xmlns:vsshell="clr-namespace:Microsoft.VisualStudio.PlatformUI;assembly=Microsoft.VisualStudio.Shell.15.0"
       xmlns:imaging="clr-namespace:Microsoft.VisualStudio.Imaging;assembly=Microsoft.VisualStudio.Imaging"
       xmlns:catalog="clr-namespace:Microsoft.VisualStudio.Imaging;assembly=Microsoft.VisualStudio.ImageCatalog" """

let private stylesXaml =
    $"""
<ResourceDictionary {xmlns}>
  <!-- Tooltips in the colors of the Visual Studio theme. -->
  <Style TargetType="ToolTip">
    <Setter Property="Background" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolTipBrushKey}}}}"/>
    <Setter Property="Foreground" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolTipTextBrushKey}}}}"/>
    <Setter Property="BorderBrush" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.ToolTipBorderBrushKey}}}}"/>
  </Style>
  <ControlTemplate x:Key="FlatButtonTemplate" TargetType="ButtonBase">
    <Border x:Name="Bd" Background="{{TemplateBinding Background}}" BorderBrush="{{TemplateBinding BorderBrush}}"
            BorderThickness="{{TemplateBinding BorderThickness}}" Padding="{{TemplateBinding Padding}}"
            CornerRadius="3" SnapsToDevicePixels="True">
      <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="False"/>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property="IsMouseOver" Value="True">
        <Setter TargetName="Bd" Property="Background" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarMouseOverBackgroundBeginBrushKey}}}}"/>
        <Setter TargetName="Bd" Property="BorderBrush" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarSelectedBorderBrushKey}}}}"/>
      </Trigger>
      <!-- A focusable button (CellAction) shows the keyboard focus as the pointer. -->
      <Trigger Property="IsKeyboardFocused" Value="True">
        <Setter TargetName="Bd" Property="Background" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarMouseOverBackgroundBeginBrushKey}}}}"/>
        <Setter TargetName="Bd" Property="BorderBrush" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarSelectedBorderBrushKey}}}}"/>
      </Trigger>
      <Trigger Property="IsPressed" Value="True">
        <Setter TargetName="Bd" Property="Background" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarMouseDownBackgroundBeginBrushKey}}}}"/>
      </Trigger>
      <Trigger Property="IsEnabled" Value="False">
        <Setter Property="Opacity" Value="0.35"/>
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <ControlTemplate x:Key="FlatToggleTemplate" TargetType="ToggleButton">
    <Border x:Name="Bd" Background="{{TemplateBinding Background}}" BorderBrush="{{TemplateBinding BorderBrush}}"
            BorderThickness="{{TemplateBinding BorderThickness}}" Padding="{{TemplateBinding Padding}}"
            CornerRadius="3" SnapsToDevicePixels="True">
      <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="False"/>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property="IsChecked" Value="True">
        <Setter TargetName="Bd" Property="Background" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarSelectedBrushKey}}}}"/>
        <Setter TargetName="Bd" Property="BorderBrush" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarSelectedBorderBrushKey}}}}"/>
      </Trigger>
      <Trigger Property="IsMouseOver" Value="True">
        <Setter TargetName="Bd" Property="Background" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarMouseOverBackgroundBeginBrushKey}}}}"/>
        <Setter TargetName="Bd" Property="BorderBrush" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarSelectedBorderBrushKey}}}}"/>
      </Trigger>
      <Trigger Property="IsEnabled" Value="False">
        <Setter Property="Opacity" Value="0.35"/>
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style x:Key="ToolButton" TargetType="Button">
    <Setter Property="Template" Value="{{StaticResource FlatButtonTemplate}}"/>
    <Setter Property="Background" Value="Transparent"/>
    <Setter Property="BorderBrush" Value="Transparent"/>
    <Setter Property="BorderThickness" Value="1"/>
    <Setter Property="Foreground" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarTextActiveBrushKey}}}}"/>
    <Setter Property="Padding" Value="5,3"/>
    <Setter Property="Margin" Value="1,0"/>
    <Setter Property="Focusable" Value="False"/>
    <Setter Property="ToolTipService.ShowOnDisabled" Value="True"/>
  </Style>

  <Style x:Key="ToolToggle" TargetType="ToggleButton">
    <Setter Property="Template" Value="{{StaticResource FlatToggleTemplate}}"/>
    <Setter Property="Background" Value="Transparent"/>
    <Setter Property="BorderBrush" Value="Transparent"/>
    <Setter Property="BorderThickness" Value="1"/>
    <Setter Property="Foreground" Value="{{DynamicResource {{x:Static vsshell:EnvironmentColors.CommandBarTextActiveBrushKey}}}}"/>
    <Setter Property="Padding" Value="5,3"/>
    <Setter Property="Margin" Value="1,0"/>
    <Setter Property="Focusable" Value="False"/>
  </Style>

  <!-- Tab can go to the buttons of a cell: the template shows the focus. -->
  <Style x:Key="CellAction" TargetType="Button" BasedOn="{{StaticResource ToolButton}}">
    <Setter Property="Padding" Value="3,1"/>
    <Setter Property="Margin" Value="0"/>
    <Setter Property="Focusable" Value="True"/>
    <Setter Property="FocusVisualStyle" Value="{{x:Null}}"/>
  </Style>

  <Style x:Key="Chip" TargetType="ButtonBase">
    <Setter Property="Background" Value="{{DynamicResource fsi.Chip}}"/>
    <Setter Property="Foreground" Value="{{DynamicResource fsi.Foreground}}"/>
    <Setter Property="BorderThickness" Value="0"/>
    <Setter Property="Padding" Value="6,0,6,1"/>
    <Setter Property="Margin" Value="8,0,0,0"/>
    <Setter Property="FontSize" Value="11"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Focusable" Value="False"/>
    <Setter Property="VerticalAlignment" Value="Center"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="ButtonBase">
          <Border x:Name="Bd" Background="{{TemplateBinding Background}}" CornerRadius="8" Padding="{{TemplateBinding Padding}}">
            <ContentPresenter VerticalAlignment="Center" RecognizesAccessKey="False"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Bd" Property="Background" Value="{{DynamicResource fsi.CellBorder}}"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key="Link" TargetType="Button">
    <Setter Property="Foreground" Value="{{DynamicResource fsi.Accent}}"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Focusable" Value="False"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="Button">
          <TextBlock x:Name="T" Text="{{TemplateBinding Content}}" Background="Transparent"/>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="T" Property="TextDecorations" Value="Underline"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key="InputBox" TargetType="TextBox">
    <Setter Property="Background" Value="{{DynamicResource {{x:Static vsshell:CommonControlsColors.TextBoxBackgroundBrushKey}}}}"/>
    <Setter Property="Foreground" Value="{{DynamicResource {{x:Static vsshell:CommonControlsColors.TextBoxTextBrushKey}}}}"/>
    <Setter Property="BorderBrush" Value="{{DynamicResource {{x:Static vsshell:CommonControlsColors.TextBoxBorderFocusedBrushKey}}}}"/>
    <Setter Property="CaretBrush" Value="{{DynamicResource {{x:Static vsshell:CommonControlsColors.TextBoxTextBrushKey}}}}"/>
    <Setter Property="Padding" Value="3,2"/>
  </Style>

  <Style x:Key="TableHeader" TargetType="DataGridColumnHeader">
    <Setter Property="Background" Value="{{DynamicResource fsi.Header}}"/>
    <Setter Property="Foreground" Value="{{DynamicResource fsi.Foreground}}"/>
    <Setter Property="BorderBrush" Value="{{DynamicResource fsi.CellBorder}}"/>
    <Setter Property="BorderThickness" Value="0,0,1,1"/>
    <Setter Property="Padding" Value="6,3"/>
    <Setter Property="FontWeight" Value="SemiBold"/>
  </Style>

  <Style x:Key="TableCell" TargetType="DataGridCell">
    <Setter Property="BorderThickness" Value="0"/>
    <Setter Property="Padding" Value="6,2"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="DataGridCell">
          <Border Background="{{TemplateBinding Background}}" Padding="{{TemplateBinding Padding}}">
            <ContentPresenter/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property="IsSelected" Value="True">
        <Setter Property="Background" Value="{{DynamicResource {{x:Static vsshell:TreeViewColors.SelectedItemActiveBrushKey}}}}"/>
        <Setter Property="Foreground" Value="{{DynamicResource {{x:Static vsshell:TreeViewColors.SelectedItemActiveTextBrushKey}}}}"/>
      </Trigger>
    </Style.Triggers>
  </Style>
</ResourceDictionary>
"""

let private palette =
    [
        "fsi.Background", Palette.Background
        "fsi.Foreground", Palette.Foreground
        "fsi.Dim", Palette.Dim
        "fsi.Accent", Palette.Accent
        "fsi.Error", Palette.Error
        "fsi.Warning", Palette.Warning
        "fsi.Success", Palette.Success
        "fsi.CellBorder", Palette.CellBorder
        "fsi.Header", Palette.HeaderBackground
        "fsi.Chip", Palette.ChipBackground
        "fsi.Code", Palette.CodeBackground
    ]

/// The styles above and the palette brushes (fsi.*), for the window's root element.
let createResources () =
    let resources = XamlReader.Parse stylesXaml :?> ResourceDictionary

    for key, brush in palette do
        resources[key] <- brush

    resources

let style (owner: FrameworkElement) (key: string) = owner.FindResource key :?> Style

let crisp (moniker: ImageMoniker) (size: float) =
    CrispImage(Moniker = moniker, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center)

/// A Yes/No question. No is the default button: Enter must not remove work by accident.
let private askYesNo (question: string) =
    VsShellUtilities.ShowMessageBox(
        ServiceProvider.GlobalProvider,
        question,
        "F# Interactive",
        Microsoft.VisualStudio.Shell.Interop.OLEMSGICON.OLEMSGICON_QUERY,
        Microsoft.VisualStudio.Shell.Interop.OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
        Microsoft.VisualStudio.Shell.Interop.OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND
    ) = int VSConstants.MessageBoxResult.IDYES

/// Tells that something failed, for example a file that cannot be written.
let showError (message: string) =
    VsShellUtilities.ShowMessageBox(
        ServiceProvider.GlobalProvider,
        message,
        "F# Interactive",
        Microsoft.VisualStudio.Shell.Interop.OLEMSGICON.OLEMSGICON_CRITICAL,
        Microsoft.VisualStudio.Shell.Interop.OLEMSGBUTTON.OLEMSGBUTTON_OK,
        Microsoft.VisualStudio.Shell.Interop.OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST
    )
    |> ignore

/// Asks before a reset that removes much work (the setting "Ask before Reset or Clear removes
/// work"). `question` makes the text from what the reset removes. True when the reset can go on.
let private confirmWith (question: int -> float -> string option) (session: SessionManager) =
    if not Settings.current.ConfirmReset then
        true
    else
        let cells, milliseconds = session.ResetLoss

        match question cells milliseconds with
        | None -> true
        | Some question -> askYesNo question

/// Asks before a reset that removes much work. True when the reset can go on.
let confirmReset session = confirmWith Echo.resetQuestion session

/// Asks before Clear removes cells that no script or notebook has. True when Clear can go on.
let confirmClear (session: SessionManager) =
    if not Settings.current.ConfirmReset || not session.HasUnsavedWork then
        true
    else
        let cells = session.Cells |> Seq.filter (fun c -> not (String.IsNullOrEmpty c.Code)) |> Seq.length
        askYesNo (Echo.clearQuestion cells)

/// Asks before the reset that attaching the debugger needs, when it removes much work.
let confirmDebugReset session = confirmWith Echo.debugResetQuestion session

let text (value: string) (brush: Brush) =
    let t = TextBlock(Text = value, VerticalAlignment = VerticalAlignment.Center)
    if not (isNull brush) then t.Foreground <- brush
    t

/// Runs for F# code, formatted as the editor formats it: the lexer's colors and formats, and the
/// compiler's colors and formats of the names in `colors` (null for none). The format (weight,
/// italic, family) comes from Fonts and Colors; `Palette.FormatsChanged` says when to make the runs again.
let coloredCodeInlines (code: string) (colors: FSharp.Interactive.Protocol.ColorSpan[]) : Inline list =
    [
        for part in Coloring.parts code (Lexer.tokenize code) colors do
            let run = Run(code.Substring(part.Start, part.Length))

            let format =
                match part.Kind, part.Token with
                | null, Lexer.TokenKind.Identifier -> Palette.CodeFormat
                | null, token ->
                    run.Foreground <- Palette.tokenBrush token
                    Palette.tokenFormat token
                | kind, _ ->
                    match Palette.kindBrush kind with
                    | null -> ()
                    | b -> run.Foreground <- b

                    Palette.kindFormat kind

            Palette.formatRun run format
            run :> Inline
    ]

/// Runs for F# code, colored by the lexer.
let codeInlines (code: string) : Inline list = coloredCodeInlines code null

let copyToClipboard (value: string) =
    try
        Clipboard.SetText(if isNull value then "" else value)
    with e ->
        Log.exn "clipboard" e

/// Opens `path` in the editor with the caret at a 1-based line and 0-based column.
let openDocumentAt (path: string) (line: int) (column: int) =
    ThreadHelper.ThrowIfNotOnUIThread()

    try
        if File.Exists path then
            let mutable hierarchy = null
            let mutable itemId = 0u
            let mutable frame = null
            let mutable view: IVsTextView = null
            VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, path, Guid.Empty, &hierarchy, &itemId, &frame, &view)

            if not (isNull view) then
                let line = max 0 (line - 1)
                view.SetCaretPos(line, max 0 column) |> ignore
                view.CenterLines(line, 1) |> ignore
                frame.Show() |> ignore
    with e ->
        Log.exn $"open {path}" e

/// Opens text in a new editor document (for output too long for the window).
let openText (title: string) (content: string) =
    try
        let path = Path.Combine(Path.GetTempPath(), "FSharpInteractive", title)
        Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
        File.WriteAllText(path, content)
        openDocumentAt path 1 0
    with e ->
        Log.exn "open text" e

/// The buttons over the top right of an element: a FlowDocumentScrollViewer does not float a Floater.
[<Sealed>]
type private HoverOverlay(viewer: UIElement, content: FrameworkElement) as this =
    inherit Adorner(viewer)
    do this.AddVisualChild content

    member val Position = Point() with get, set
    override _.VisualChildrenCount = 1
    override _.GetVisualChild _ = content :> Visual

    override _.MeasureOverride(constraintSize) =
        content.Measure constraintSize
        content.DesiredSize

    override this.ArrangeOverride(finalSize) =
        content.Arrange(Rect(this.Position, content.DesiredSize))
        finalSize

/// Shows `panel` at the top right of `paragraph` while the pointer is on the paragraph or the panel.
let hoverActions (paragraph: Paragraph) (panel: FrameworkElement) =
    let rec viewerOf (o: DependencyObject) : FlowDocumentScrollViewer =
        match o with
        | null -> null
        | :? FlowDocumentScrollViewer as v -> v
        | :? FrameworkContentElement as e -> viewerOf e.Parent
        | o -> viewerOf (LogicalTreeHelper.GetParent o)

    // The visual that lays out the document's text (FlowDocumentView, an internal type).
    let rec renderScope (v: DependencyObject) : FrameworkElement =
        let mutable found = null

        for i in 0 .. VisualTreeHelper.GetChildrenCount v - 1 do
            if isNull found then
                match VisualTreeHelper.GetChild(v, i) with
                | :? FrameworkElement as e when e.GetType().Name = "FlowDocumentView" -> found <- e
                | child -> found <- renderScope child

        found

    let mutable shown: (AdornerLayer * HoverOverlay) option = None
    // One overlay: it is the panel's parent, and a panel can have only one.
    let mutable overlay: HoverOverlay option = None
    // The scroll handler is on the viewer, which lives longer than the paragraph: it is there only
    // while the buttons show, so that the viewer does not keep the paragraphs of old cells.
    let mutable watching: (FlowDocumentScrollViewer * ScrollChangedEventHandler) option = None

    let hide () =
        match watching with
        | Some(viewer, handler) ->
            watching <- None
            viewer.RemoveHandler(ScrollViewer.ScrollChangedEvent, handler)
        | None -> ()

        match shown with
        | Some(layer, o) ->
            shown <- None
            try layer.Remove o with e -> Log.exn "hover actions" e
        | None -> ()

    let show () =
      // An exception in a mouse handler would end Visual Studio: the buttons are not worth that.
      try
        if shown.IsNone then
            match viewerOf paragraph with
            | null -> ()
            | viewer ->
                match AdornerLayer.GetAdornerLayer viewer, renderScope viewer with
                | null, _
                | _, null -> ()
                | layer, scope ->
                    // A scroll moves the paragraph away from the buttons: they go until the next hover.
                    if watching.IsNone then
                        let handler = ScrollChangedEventHandler(fun _ e -> if e.VerticalChange <> 0.0 then hide ())
                        viewer.AddHandler(ScrollViewer.ScrollChangedEvent, handler)
                        watching <- Some(viewer, handler)

                    let toViewer = scope.TransformToAncestor viewer
                    let top = toViewer.Transform(paragraph.ContentStart.GetCharacterRect(LogicalDirection.Forward).TopLeft).Y
                    let right = toViewer.Transform(Point(scope.ActualWidth, 0.0)).X
                    panel.Measure(Size(Double.PositiveInfinity, Double.PositiveInfinity))

                    let o =
                        match overlay with
                        | Some o -> o
                        | None ->
                            let o = HoverOverlay(viewer, panel)
                            overlay <- Some o
                            o

                    o.Position <- Point(right - panel.DesiredSize.Width - 4.0, max 0.0 (top - 2.0))
                    layer.Add o
                    o.InvalidateArrange()
                    shown <- Some(layer, o)
      with e ->
          Log.exn "hover actions" e

    let hideSoon () =
        let timer = Threading.DispatcherTimer(Interval = TimeSpan.FromMilliseconds 250.0)

        timer.Tick.Add(fun _ ->
            timer.Stop()
            if not paragraph.IsMouseOver && not panel.IsMouseOver then hide ())

        timer.Start()

    // MouseMove too: after a scroll, the pointer can be on the paragraph without entering it.
    paragraph.MouseMove.Add(fun _ -> show ())
    paragraph.MouseLeave.Add(fun _ -> hideSoon ())
    panel.MouseLeave.Add(fun _ -> hideSoon ())
