// WinForms in F# Interactive: the window stays open and answers between cells.

let form = new System.Windows.Forms.Form(Text = "From F# Interactive", Width = 420, Height = 200)
let label = new System.Windows.Forms.Label(Dock = System.Windows.Forms.DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleCenter, Font = new System.Drawing.Font("Segoe UI", 16.0f))
form.Controls.Add label
form.Show()

let mutable count = 0
let timer = new System.Windows.Forms.Timer(Interval = 100)
timer.Tick.Add(fun _ -> count <- count + 1; label.Text <- $"{count} ticks")
timer.Start()

count

timer.Stop(); form.Close()
