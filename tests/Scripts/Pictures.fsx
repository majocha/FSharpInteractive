// Pictures in F# Interactive: a value that is a System.Drawing.Image, or the bytes of an image file,
// shows under its cell. Right-click the picture to copy or save it.

let picture =
    let bmp = new System.Drawing.Bitmap(360, 120)
    use g = System.Drawing.Graphics.FromImage bmp
    g.SmoothingMode <- System.Drawing.Drawing2D.SmoothingMode.AntiAlias
    g.Clear(System.Drawing.Color.FromArgb(30, 30, 46))
    for i in 0..11 do
        let x = 20 + i * 28
        let h = int (40.0 + 35.0 * sin (float i / 2.0))
        use brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(120 + i * 10, 140, 220))
        g.FillRectangle(brush, x, 110 - h, 20, h)
    bmp

let pngBytes =
    use stream = new System.IO.MemoryStream()
    picture.Save(stream, System.Drawing.Imaging.ImageFormat.Png)
    stream.ToArray()
