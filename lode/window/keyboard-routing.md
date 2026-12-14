# Keyboard routing in the window

The window inherits the key bindings of the text editor (`VSFPROPID_InheritKeyBindings` with
`TextEditorCommandUI`, in `Ui/ToolWindow.fs`). Thus the input box works like an editor. As a
result, many keys do not come to WPF as key events. Visual Studio sends them to the window as
editor commands (`VSStd2K`), and then the WPF control does not get the key.

```mermaid
flowchart TD
  Key[Key press] --> VS{Key bound to an editor command?}
  VS -- no --> WPF[WPF key and text events]
  VS -- yes --> Win["InteractiveToolWindow (IOleCommandTarget)"]
  Win --> Cmd{"Command(group, id) gives a WindowCommand?"}
  Cmd -- yes --> Handle[The window handles it]
  Cmd -- no --> Next{Input box has the focus?}
  Next -- yes --> Input[Input box text view]
  Next -- no --> Base[Package commands]
```

## Rules

- The editor commands include `RETURN` (Enter), `CANCEL` (Esc), `TAB`, `BACKTAB`, and the
  standard commands Copy and Select All.
- `InteractiveToolWindow.Command` finds the commands that the window handles, in one match on the
  `WindowCommand` union. `QueryStatus` and `Exec` both use it.
- A `PreviewKeyDown` handler for Enter or Esc on a WPF control in the window is not sufficient.
  Also add a `WindowCommand` case for the control. The find box and the box for the program's input
  (`Console.ReadLine`) use both.
- `TranscriptHasFocus` is false while the box for the program's input has the focus. Thus Tab, Esc,
  Copy and Select All in that box do not go to the transcript.
- Typing in the transcript goes to the input box: `viewer.PreviewTextInput` in
  `Ui/InteractiveControl.fs`. Preview events tunnel from the viewer down, so the viewer sees the
  text before a text box in a cell. The handler ignores text whose source is a `TextBoxBase`.
  Without this check, typing in the box for the program's input moved the focus to the input box.

## When you add a focusable control to the window

Check these items in the Exp instance:

1. Typing goes to the control.
2. Enter and Esc do what the control needs.
3. Tab and Shift+Tab move the focus as expected.
4. Copy and Select All act on the control, not on the transcript.

Related: [DESIGN.md](../../docs/DESIGN.md), sections "Input editor" and "Menus of the window".
