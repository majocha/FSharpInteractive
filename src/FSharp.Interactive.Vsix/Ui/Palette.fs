/// Colors and fonts of the transcript. Code looks as it does in the editor: the same font, the same
/// classification colors, the same background. A theme change updates the brushes in place, so
/// text already shown follows it.
module FSharp.Interactive.Ui.Palette

open System
open System.Collections.Generic
open System.Windows
open System.Windows.Data
open System.Windows.Media

open Microsoft.VisualStudio.Text.Classification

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

let private changed = Event<unit>()

[<CLIEvent>]
let Changed = changed.Publish

let private luminance (c: Color) =
    (0.2126 * float c.R + 0.7152 * float c.G + 0.0722 * float c.B) / 255.0

let private blend (a: Color) (b: Color) (amount: float) =
    let mix (x: byte) (y: byte) = byte (float x + (float y - float x) * amount)
    Color.FromRgb(mix a.R b.R, mix a.G b.G, mix a.B b.B)

let private colorOf (b: Brush) (fallback: Color) =
    match b with
    | :? SolidColorBrush as s -> s.Color
    | _ -> fallback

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
        changed.Trigger()
    with e ->
        FSharp.Interactive.Log.exn "palette" e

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
