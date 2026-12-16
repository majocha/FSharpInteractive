/// Colors, fonts and text options of the transcript. Code looks as it does in the editor: the same
/// font, the same classification colors, the same background, the same text rendering. A theme
/// change updates the brushes in place, so text already shown follows it.
module FSharp.Interactive.Ui.Palette

open System
open System.Collections.Generic
open System.Windows
open System.Windows.Data
open System.Windows.Documents
open System.Windows.Media

open Microsoft.VisualStudio.Text.Classification
open Microsoft.VisualStudio.Text.Formatting

open FSharp.Interactive.Logic

let private brush (color: Color) = SolidColorBrush(color)

// The source of each palette brush.
let private sources = Dictionary<SolidColorBrush, SolidColorBrush>()

/// A palette brush: one that a theme change updates. WPF freezes a brush that a template gets
/// through a resource (fsi.* in a ControlTemplate), and then a theme change cannot set its color.
/// A brush whose Color has a binding cannot be frozen: its color comes from a source brush, and
/// `setColor` changes the source.
let private live (color: Color) =
    let source = SolidColorBrush(color)
    let b = SolidColorBrush(color)
    BindingOperations.SetBinding(b, SolidColorBrush.ColorProperty, Binding("Color", Source = source, Mode = BindingMode.OneWay)) |> ignore
    sources[b] <- source
    b

let private setColor (b: SolidColorBrush) (color: Color) = sources[b].Color <- color

let private rgb (value: int) =
    Color.FromRgb(byte ((value >>> 16) &&& 255), byte ((value >>> 8) &&& 255), byte (value &&& 255))

let Background = live Colors.White
let Foreground = live Colors.Black
let Keyword = live Colors.Blue
let String = live Colors.Brown
let Comment = live Colors.Green
let Number = live Colors.Black
let Operator = live Colors.Black
let Preprocessor = live Colors.Gray
let TypeName = live Colors.Teal
let Dim = live Colors.Gray
let Error = live Colors.Red
let Warning = live Colors.DarkOrange
let Success = live Colors.Green
let Accent = live Colors.RoyalBlue
let CellBorder = live Colors.LightGray
let HeaderBackground = live Colors.WhiteSmoke
let ChipBackground = live Colors.Gainsboro
let CodeBackground = live Colors.WhiteSmoke

// The brush of each compiler kind (Logic/Coloring.fs).
let private kindBrushes =
    let brushes = Dictionary<string, SolidColorBrush>(StringComparer.Ordinal)

    for kind in Coloring.kinds do
        brushes[kind] <- live Colors.Black

    brushes

let mutable CodeFont = FontFamily "Cascadia Mono, Consolas"
let mutable CodeSize = 13.0
let mutable IsDark = false

/// The format of a run of code, apart from its color: the typeface, the decorations and the
/// background that Fonts and Colors (or an extension that changes the format map) gives to a
/// classification. The weight can be any weight of a variable font.
type RunFormat =
    {
        Family: FontFamily
        Weight: FontWeight
        Style: FontStyle
        Stretch: FontStretch
        /// Null: none.
        Decorations: TextDecorationCollection
        /// Null: the background of the code.
        Background: Brush
    }

let private normalFormat =
    {
        Family = CodeFont
        Weight = FontWeights.Normal
        Style = FontStyles.Normal
        Stretch = FontStretches.Normal
        Decorations = null
        Background = null
    }

/// The format of the default text (identifiers, punctuation, console output).
let mutable CodeFormat = normalFormat

// The classifications of each lexer token, as `update` reads their colors. A token that is not
// here has the default format.
let private tokenClassifications =
    dict
        [
            Lexer.TokenKind.Keyword, [ "keyword" ]
            Lexer.TokenKind.String, [ "string" ]
            Lexer.TokenKind.Comment, [ "comment" ]
            Lexer.TokenKind.Number, [ "number" ]
            Lexer.TokenKind.Operator, [ "operator" ]
            Lexer.TokenKind.Preprocessor, [ "preprocessor keyword" ]
            Lexer.TokenKind.TypeVariable, [ "class name"; "type" ]
        ]

let private tokenFormats = Dictionary<Lexer.TokenKind, RunFormat>()
let private kindFormats = Dictionary<string, RunFormat>(StringComparer.Ordinal)

/// How the window draws text: the editor's options "TextView/TextFormattingMode" and
/// "TextView/TextRenderingMode". Without them WPF uses Ideal formatting, which is not as sharp as
/// the editor.
let mutable TextFormatting = TextFormattingMode.Display
let mutable TextRendering = TextRenderingMode.Auto

let private changed = Event<unit>()

[<CLIEvent>]
let Changed = changed.Publish

let private formatsChanged = Event<unit>()

/// The formats of the runs changed (not only the colors): code already shown must be drawn again.
[<CLIEvent>]
let FormatsChanged = formatsChanged.Publish

/// The names of the editor options that `updateText` reads.
let textOptionNames = set [ "TextView/TextFormattingMode"; "TextView/TextRenderingMode" ]

/// Reads the editor's text options from the global editor options. Call on the UI thread, again
/// when they change.
let updateText (options: Microsoft.VisualStudio.Text.Editor.IEditorOptions) =
    try
        let get (name: string) =
            if options.IsOptionDefined(name, false) then options.GetOptionValue name else null

        // EditorTextFormattingMode: Automatic, Ideal or Display. The window has no zoom, so
        // Automatic is Display, as in the editor at 100%.
        TextFormatting <-
            match get "TextView/TextFormattingMode" with
            | :? Enum as e when e.ToString() = "Ideal" -> TextFormattingMode.Ideal
            | _ -> TextFormattingMode.Display

        TextRendering <-
            match get "TextView/TextRenderingMode" with
            | :? TextRenderingMode as m -> m
            | _ -> TextRenderingMode.Auto

        changed.Trigger()
    with e ->
        FSharp.Interactive.Log.exn "text options" e

/// Gives an element (and the elements in it) the editor's text options.
let applyText (element: DependencyObject) =
    TextOptions.SetTextFormattingMode(element, TextFormatting)
    TextOptions.SetTextRenderingMode(element, TextRendering)
    // ClearType stays on where the background is opaque, also in a layer (for example an animation).
    RenderOptions.SetClearTypeHint(element, ClearTypeHint.Enabled)

let private luminance (c: Color) =
    (0.2126 * float c.R + 0.7152 * float c.G + 0.0722 * float c.B) / 255.0

let private blend (a: Color) (b: Color) (amount: float) =
    let mix (x: byte) (y: byte) = byte (float x + (float y - float x) * amount)
    Color.FromRgb(mix a.R b.R, mix a.G b.G, mix a.B b.B)

let private colorOf (b: Brush) (fallback: Color) =
    match b with
    | :? SolidColorBrush as s -> s.Color
    | _ -> fallback

// The format of a classification. The F# editor and Fonts and Colors set Bold and Italic; an
// extension can also set the typeface (another weight or family).
let private formatOf (defaults: TextFormattingRunProperties) (background: Color) (p: TextFormattingRunProperties) =
    let typeface = if p.TypefaceEmpty then defaults.Typeface else p.Typeface
    let defaultFamily = defaults.Typeface.FontFamily

    {
        Family = (if typeface.FontFamily.Source = defaultFamily.Source then defaultFamily else typeface.FontFamily)
        // A weight in the typeface (for example from a variable font) is exact; Bold only makes
        // the default weight bold.
        Weight =
            if typeface.Weight <> defaults.Typeface.Weight then typeface.Weight
            elif not p.BoldEmpty && p.Bold then FontWeights.Bold
            else typeface.Weight
        Style = (if not p.ItalicEmpty && p.Italic then FontStyles.Italic else typeface.Style)
        Stretch = typeface.Stretch
        Decorations = (if p.TextDecorationsEmpty || p.TextDecorations.Count = 0 then null else p.TextDecorations)
        Background =
            match p.BackgroundBrush with
            | :? SolidColorBrush as b when not p.BackgroundBrushEmpty && b.Color.A > 0uy && b.Color <> background && not (obj.ReferenceEquals(b, defaults.BackgroundBrush)) -> b :> Brush
            | _ -> null
    }

// Shows a format as text, to see whether the formats changed.
let private describe (f: RunFormat) =
    let decorations = if isNull f.Decorations then 0 else f.Decorations.Count

    let background =
        match f.Background with
        | :? SolidColorBrush as b -> string b.Color
        | _ -> ""

    $"{f.Family.Source}|{f.Weight.ToOpenTypeWeight()}|{f.Style}|{f.Stretch.ToOpenTypeStretch()}|{decorations}|{background}"

let mutable private formatsKey = ""

/// Reads the editor's colors and font. Call on the UI thread, again when they change.
let update (formatMap: IClassificationFormatMap) (editorFormatMap: IEditorFormatMap) (registry: IClassificationTypeRegistryService) =
    try
        let defaults = formatMap.DefaultTextProperties
        CodeFont <- defaults.Typeface.FontFamily
        CodeSize <- defaults.FontRenderingEmSize

        let background =
            let props = editorFormatMap.GetProperties "TextView Background"

            match props[EditorFormatDefinition.BackgroundBrushId] with
            | :? SolidColorBrush as b -> b.Color
            | _ ->
                match props[EditorFormatDefinition.BackgroundColorId] with
                | :? Color as c -> c
                | _ -> Colors.White

        IsDark <- luminance background < 0.5
        let foreground = colorOf defaults.ForegroundBrush (if IsDark then Colors.Gainsboro else Colors.Black)

        let classified (names: string list) (fallback: Color) =
            names
            |> List.tryPick (fun name ->
                match registry.GetClassificationType name with
                | null -> None
                | t -> Some(colorOf (formatMap.GetTextProperties t).ForegroundBrush fallback))
            |> Option.defaultValue fallback

        setColor Background background
        setColor Foreground foreground
        setColor Keyword (classified [ "keyword" ] (if IsDark then rgb 0x569CD6 else rgb 0x0000FF))
        setColor String (classified [ "string" ] (if IsDark then rgb 0xD69D85 else rgb 0xA31515))
        setColor Comment (classified [ "comment" ] (if IsDark then rgb 0x57A64A else rgb 0x008000))
        setColor Number (classified [ "number" ] foreground)
        setColor Operator (classified [ "operator" ] foreground)
        setColor Preprocessor (classified [ "preprocessor keyword" ] (if IsDark then rgb 0x9B9B9B else rgb 0x808080))
        setColor TypeName (classified [ "class name"; "type" ] (if IsDark then rgb 0x4EC9B0 else rgb 0x2B91AF))

        for KeyValue(kind, b) in kindBrushes do
            setColor b (classified (Coloring.classifications kind) foreground)

        setColor Dim (blend foreground background 0.45)
        setColor Error ((if IsDark then rgb 0xF48771 else rgb 0xC72E0F))
        setColor Warning ((if IsDark then rgb 0xCCA700 else rgb 0x9A6700))
        setColor Success ((if IsDark then rgb 0x89D185 else rgb 0x388A34))
        setColor Accent ((if IsDark then rgb 0x4FC1FF else rgb 0x0066BF))
        setColor CellBorder (blend background foreground 0.12)
        setColor HeaderBackground (blend background foreground 0.04)
        setColor CodeBackground (blend background foreground 0.035)
        setColor ChipBackground (blend background foreground 0.10)

        let format (names: string list) =
            names
            |> List.tryPick (fun name ->
                match registry.GetClassificationType name with
                | null -> None
                | t -> Some(formatOf defaults background (formatMap.GetTextProperties t)))

        CodeFormat <- formatOf defaults background defaults
        tokenFormats.Clear()
        kindFormats.Clear()

        for KeyValue(token, names) in tokenClassifications do
            tokenFormats[token] <- format names |> Option.defaultValue CodeFormat

        for kind in Coloring.kinds do
            kindFormats[kind] <- format (Coloring.classifications kind) |> Option.defaultValue CodeFormat

        let key =
            System.String.Join(
                ";",
                seq {
                    describe CodeFormat
                    for KeyValue(token, f) in tokenFormats do $"{token}={describe f}"
                    for KeyValue(kind, f) in kindFormats do $"{kind}={describe f}"
                }
            )

        let formatsDiffer = key <> formatsKey
        formatsKey <- key
        changed.Trigger()

        if formatsDiffer then
            FSharp.Interactive.Log.write "editor formats changed"
            formatsChanged.Trigger()
    with e ->
        FSharp.Interactive.Log.exn "palette" e

/// The format of a lexer token.
let tokenFormat (kind: Lexer.TokenKind) =
    match tokenFormats.TryGetValue kind with
    | true, f -> f
    | _ -> CodeFormat

/// The format of a compiler kind (a SemanticClassificationType name).
let kindFormat (kind: string) =
    match kindFormats.TryGetValue kind with
    | true, f -> f
    | _ -> CodeFormat

/// Gives a run a format.
let formatRun (run: TextElement) (f: RunFormat) =
    run.FontFamily <- f.Family
    run.FontWeight <- f.Weight
    run.FontStyle <- f.Style
    run.FontStretch <- f.Stretch

    match run, f.Decorations with
    | :? Inline as i, d when not (isNull d) -> i.TextDecorations <- d
    | _ -> ()

    if not (isNull f.Background) then
        run.Background <- f.Background

/// Gives a text element the code font: the family, size, weight, style and stretch of the editor's
/// default text.
let codeFont (element: TextElement) =
    element.FontSize <- CodeSize
    formatRun element CodeFormat

/// The brush for a lexer token.
let tokenBrush (kind: Lexer.TokenKind) : Brush =
    match kind with
    | Lexer.TokenKind.Keyword -> Keyword
    | Lexer.TokenKind.String -> String
    | Lexer.TokenKind.Comment -> Comment
    | Lexer.TokenKind.Number -> Number
    | Lexer.TokenKind.Operator -> Operator
    | Lexer.TokenKind.Preprocessor -> Preprocessor
    | Lexer.TokenKind.TypeVariable -> TypeName
    | _ -> Foreground

/// The brush for a compiler kind (a SemanticClassificationType name); null for a kind without a color.
let kindBrush (kind: string) : Brush =
    match kindBrushes.TryGetValue kind with
    | true, b -> b
    | _ -> null

/// The brush for an ANSI color; null for the default.
let terminalBrush (color: Terminal.Color) : Brush =
    match color with
    | Terminal.Default -> null
    | Terminal.Palette i -> brush (rgb (Terminal.paletteColor IsDark i)) :> Brush
    | Terminal.Rgb v -> brush (rgb v) :> Brush
