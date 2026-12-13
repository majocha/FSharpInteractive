/// A small chart for a collection of numbers: a line for values in order, dots for (x, y) pairs
/// that are not in x order. The pointer shows the nearest point.
module FSharp.Interactive.Ui.Chart

open System
open System.Globalization
open System.Windows
open System.Windows.Controls
open System.Windows.Input
open System.Windows.Media
open System.Windows.Shapes

open FSharp.Interactive.Protocol

let private plotWidth = 460.0
let private plotHeight = 140.0
let private left = 60.0
let private top = 8.0
let private bottom = 20.0
let private right = 12.0

/// A short label: "1.5", "12,000", "3.2e-07".
let format (v: float) =
    let a = abs v
    if v = 0.0 then "0"
    elif a >= 1e6 || a < 1e-3 then v.ToString("0.##e+0", CultureInfo.InvariantCulture)
    elif a >= 100.0 then v.ToString("#,0", CultureInfo.InvariantCulture)
    else v.ToString("0.###", CultureInfo.InvariantCulture)

/// Three to six round tick values that cover [lo, hi].
let ticks (lo: float) (hi: float) =
    let span = hi - lo
    let raw = span / 4.0
    let magnitude = Math.Pow(10.0, Math.Floor(Math.Log10 raw))
    let step =
        [ 1.0; 2.0; 2.5; 5.0; 10.0 ]
        |> List.map (fun m -> m * magnitude)
        |> List.find (fun s -> span / s <= 5.0)
    let first = Math.Ceiling(lo / step) * step
    [ for i in 0..10 do
          let t = first + float i * step
          if t <= hi + step * 1e-9 then Math.Round(t / step) * step ]

/// [lo, hi] with a little room, and a range of 1 around a single value.
let private range (values: float[]) =
    let lo = Array.min values
    let hi = Array.max values
    if lo = hi then
        let pad = if lo = 0.0 then 1.0 else abs lo * 0.1
        lo - pad, hi + pad
    else
        let pad = (hi - lo) * 0.05
        lo - pad, hi + pad

let private isFinite (v: float) = not (Double.IsNaN v || Double.IsInfinity v)

let private label (text: string) (brush: Brush) =
    TextBlock(Text = text, Foreground = brush, FontFamily = Palette.CodeFont, FontSize = 11.0)

let create (result: ChartResult) : FrameworkElement =
    let indexed = isNull result.xs
    let xsAll = if indexed then Array.init result.ys.Length float else result.xs

    let points =
        Array.zip xsAll result.ys
        |> Array.filter (fun (x, y) -> isFinite x && isFinite y)

    let panel = StackPanel(HorizontalAlignment = HorizontalAlignment.Left)

    if points.Length = 0 then
        panel.Children.Add(label "No numbers to draw." Palette.Dim) |> ignore
        panel :> FrameworkElement
    else
        let xs = points |> Array.map fst
        let ys = points |> Array.map snd
        let ordered = indexed || (xs |> Array.pairwise |> Array.forall (fun (a, b) -> a <= b))
        let xLo, xHi = if indexed then 0.0, float (max 1 (points.Length - 1)) else range xs
        let yLo, yHi = range ys
        let px x = left + (x - xLo) / (xHi - xLo) * plotWidth
        let py y = top + (1.0 - (y - yLo) / (yHi - yLo)) * plotHeight

        let canvas =
            Canvas(Width = left + plotWidth + right, Height = top + plotHeight + bottom, Background = Brushes.Transparent, ClipToBounds = true)

        let add (e: UIElement) = canvas.Children.Add e |> ignore

        // Grid lines and y labels.
        for t in ticks yLo yHi do
            let y = py t
            add (Line(X1 = left, X2 = left + plotWidth, Y1 = y, Y2 = y, Stroke = Palette.CellBorder, StrokeThickness = 1.0, SnapsToDevicePixels = true))
            let l = label (format t) Palette.Dim
            l.Measure(Size(infinity, infinity))
            Canvas.SetLeft(l, left - 6.0 - l.DesiredSize.Width)
            Canvas.SetTop(l, y - l.DesiredSize.Height / 2.0)
            add l

        if yLo < 0.0 && yHi > 0.0 then
            add (Line(X1 = left, X2 = left + plotWidth, Y1 = py 0.0, Y2 = py 0.0, Stroke = Palette.Dim, StrokeThickness = 1.0, StrokeDashArray = DoubleCollection [ 3.0; 3.0 ]))

        // x labels: the ends of the range.
        let xLabel (value: float) (alignRight: bool) =
            let l = label (format value) Palette.Dim
            l.Measure(Size(infinity, infinity))
            Canvas.SetLeft(l, (if alignRight then left + plotWidth - l.DesiredSize.Width else left))
            Canvas.SetTop(l, top + plotHeight + 3.0)
            add l

        xLabel (if indexed then 0.0 else xs |> Array.min) false
        xLabel (if indexed then float (points.Length - 1) else xs |> Array.max) true

        let accent = Palette.Accent

        if ordered then
            let line = PointCollection(points |> Array.map (fun (x, y) -> Point(px x, py y)))
            let area = PointCollection(line)
            let baseline = py (max yLo (min yHi 0.0))
            area.Add(Point(px (fst points[points.Length - 1]), baseline))
            area.Add(Point(px (fst points[0]), baseline))
            add (Polygon(Points = area, Fill = accent, Opacity = 0.12))
            add (Polyline(Points = line, Stroke = accent, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round))

            if points.Length <= 40 then
                for x, y in points do
                    let dot = Ellipse(Width = 4.0, Height = 4.0, Fill = accent)
                    Canvas.SetLeft(dot, px x - 2.0)
                    Canvas.SetTop(dot, py y - 2.0)
                    add dot
        else
            let dots = GeometryGroup()
            for x, y in points do
                dots.Children.Add(EllipseGeometry(Point(px x, py y), 2.5, 2.5))
            add (Path(Data = dots, Fill = accent, Opacity = 0.8))

        // The nearest point under the pointer.
        let marker = Ellipse(Width = 8.0, Height = 8.0, Stroke = accent, StrokeThickness = 2.0, Fill = Palette.Background, Visibility = Visibility.Collapsed, IsHitTestVisible = false)
        let readout = Border(Background = Palette.ChipBackground, CornerRadius = CornerRadius 3.0, Padding = Thickness(5.0, 1.0, 5.0, 1.0), Visibility = Visibility.Collapsed, IsHitTestVisible = false)
        let readoutText = label "" Palette.Foreground
        readout.Child <- readoutText
        add marker
        add readout

        canvas.MouseMove.Add(fun e ->
            let p = e.GetPosition canvas
            let nearest =
                points
                |> Array.minBy (fun (x, y) ->
                    let dx = px x - p.X
                    if ordered then abs dx else dx * dx + (py y - p.Y) ** 2.0)
            let x, y = nearest
            Canvas.SetLeft(marker, px x - 4.0)
            Canvas.SetTop(marker, py y - 4.0)
            readoutText.Text <- (if indexed then $"[{int x}] = {format y}" else $"({format x}, {format y})")
            readout.Measure(Size(infinity, infinity))
            let w = readout.DesiredSize.Width
            Canvas.SetLeft(readout, min (left + plotWidth - w) (max left (px x + 8.0)))
            Canvas.SetTop(readout, (if py y > top + 30.0 then py y - 26.0 else py y + 10.0))
            marker.Visibility <- Visibility.Visible
            readout.Visibility <- Visibility.Visible)

        canvas.MouseLeave.Add(fun _ ->
            marker.Visibility <- Visibility.Collapsed
            readout.Visibility <- Visibility.Collapsed)

        panel.Children.Add canvas |> ignore

        let count =
            if result.total > result.ys.Length then $"the first {result.ys.Length} of {result.total} points"
            else $"{points.Length} points"

        // Rounding noise (a mean of 7.7e-17 for values from -1 to 1) shows as 0.
        let mean =
            let m = Array.average ys
            if abs m < (Array.max ys - Array.min ys) * 1e-9 then 0.0 else m

        let summary = $"{count} · min {format (Array.min ys)} · max {format (Array.max ys)} · mean {format mean}"
        let s = label summary Palette.Dim
        s.Margin <- Thickness(left, 0.0, 0.0, 0.0)
        panel.Children.Add s |> ignore
        panel :> FrameworkElement
