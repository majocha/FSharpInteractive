/// Colors and fonts of the transcript. Code looks as it does in the editor: the same font, the same
/// classification colors, the same background. The brushes are not frozen; a theme change updates
/// them in place, so text already shown follows it.
module FSharp.Interactive.Ui.Palette

open System
open System.Windows
open System.Windows.Media

open Microsoft.VisualStudio.Text.Classification

open FSharp.Interactive.Logic

let private brush (color: Color) = SolidColorBrush(color)

let private rgb (value: int) =
    Color.FromRgb(byte ((value >>> 16) &&& 255), byte ((value >>> 8) &&& 255), byte (value &&& 255))

let Background = brush Colors.White
let Foreground = brush Colors.Black
let Keyword = brush Colors.Blue
let String = brush Colors.Brown
let Comment = brush Colors.Green
let Number = brush Colors.Black
let Operator = brush Colors.Black
let Preprocessor = brush Colors.Gray
let TypeName = brush Colors.Teal
let Dim = brush Colors.Gray
let Error = brush Colors.Red
let Warning = brush Colors.DarkOrange
let Success = brush Colors.Green
let Accent = brush Colors.RoyalBlue
let CellBorder = brush Colors.LightGray
let HeaderBackground = brush Colors.WhiteSmoke
let ChipBackground = brush Colors.Gainsboro
let CodeBackground = brush Colors.WhiteSmoke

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

        Background.Color <- background
        Foreground.Color <- foreground
        Keyword.Color <- classified [ "keyword" ] (if IsDark then rgb 0x569CD6 else rgb 0x0000FF)
        String.Color <- classified [ "string" ] (if IsDark then rgb 0xD69D85 else rgb 0xA31515)
        Comment.Color <- classified [ "comment" ] (if IsDark then rgb 0x57A64A else rgb 0x008000)
        Number.Color <- classified [ "number" ] foreground
        Operator.Color <- classified [ "operator" ] foreground
        Preprocessor.Color <- classified [ "preprocessor keyword" ] (if IsDark then rgb 0x9B9B9B else rgb 0x808080)
        TypeName.Color <- classified [ "class name"; "type" ] (if IsDark then rgb 0x4EC9B0 else rgb 0x2B91AF)
        Dim.Color <- blend foreground background 0.45
        Error.Color <- (if IsDark then rgb 0xF48771 else rgb 0xC72E0F)
        Warning.Color <- (if IsDark then rgb 0xCCA700 else rgb 0x9A6700)
        Success.Color <- (if IsDark then rgb 0x89D185 else rgb 0x388A34)
        Accent.Color <- (if IsDark then rgb 0x4FC1FF else rgb 0x0066BF)
        CellBorder.Color <- blend background foreground 0.12
        HeaderBackground.Color <- blend background foreground 0.04
        CodeBackground.Color <- blend background foreground 0.035
        ChipBackground.Color <- blend background foreground 0.10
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

/// The brush for an ANSI color; null for the default.
let terminalBrush (color: Terminal.Color) : Brush =
    match color with
    | Terminal.Default -> null
    | Terminal.Palette i -> brush (rgb (Terminal.paletteColor IsDark i)) :> Brush
    | Terminal.Rgb v -> brush (rgb v) :> Brush
