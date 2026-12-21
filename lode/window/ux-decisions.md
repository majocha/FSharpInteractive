# UX decisions of the owner

Decisions about the behavior of the window and the editor parts, with the reasons. Keep them
when you change the code nearby. [docs/guide/](../../docs/guide/) tells the behavior to users.

- **Clear asks first** when the transcript has cells with code that are not saved (Save as Script
  or Save as Notebook). Reason: Clear removes the cells, and they do not come back. In Notebook
  mode the transcript is the notebook. Reset asked first already; Clear did not.
- **Stop ends the whole run.** After Stop, the cells of the same Run to here, Run All Cells or Run all again that wait
  do not run, as after a cell that fails. Reason: a person who clicks Stop wants the run to end.
  Code that was sent apart from that run still runs.
- **The box for the program's input does not take the focus from an editor.** Code that reads
  `Console.ReadLine` and comes from an editor leaves the focus in the editor; you click the box to
  type. Code from the input box gives the focus to the box, because you work in the window then.
  Reason: a send from an editor must not move the focus.
- **Source links follow edits** while the file is open. Reason: after an edit above the code, the
  link `Demo.fsx:5–7` went to the wrong lines.
- **A long output shows its last lines**, as a terminal does. Reason: a long run shows its progress
  in the newest lines.
- **A long line has no breaks of its own.** The window wraps output only at its width. Of a line
  longer than the view shows, the view shows the end. Reason: a break every 1000 characters made a
  short row in the middle of the text. A horizontal scrollbar, as in the built-in window, needs
  the output outside the `FlowDocument`, and that breaks selection and Find across the transcript.
- **An inline result whose cell is gone stays** as text, without the link. Reason: its text still
  tells what the code gave.
- **The session follows the solution or the folder** that opens or closes, and keeps its values. It
  does not restart. Reason: the line under the input box showed the user's profile after a folder
  opened, and a restart would remove the values.
- **The code of a cell has the compiler's colors, and they do not delay the run.** The colors
  check runs at the same time as the code, and the colors come with the result. Reason: the
  transcript showed fewer colors than the editor, and a check before the run added about 30 ms
  to each run.
- **Esc in the input box clears it.** Ctrl+Z gives the text back (the owner checked this), so Esc
  asks nothing.
- **The window draws text as the editor does.** `Palette.applyText` gives the window root the
  global editor options `TextView/TextFormattingMode` and `TextView/TextRenderingMode`
  (Automatic is Display, because the window has no zoom), and `ClearTypeHint.Enabled`. Reason:
  without them WPF uses Ideal formatting, and the transcript text was blurred next to the editor.
  An element that shows text outside the root (a popup, a tooltip) does not get them.
- **Code in the window has the editor's full format, not only its colors.** Each run gets the
  typeface, decorations and background of its classification (`Palette.formatRun`). A weight in
  the typeface is exact (the owner uses an extension that sets weights of a variable font); the
  Bold flag only makes the default weight bold. The owner chose this over a read-only editor view
  for each cell: views are heavy, and they break selection, copy and Find across the transcript.
