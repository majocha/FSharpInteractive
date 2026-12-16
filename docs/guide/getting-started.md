# Getting started

## Requirements

- Visual Studio 2026 or later, with F# language support.
- The .NET SDK 10 or later. The session needs the .NET Runtime and the .NET Desktop Runtime 10 or
  later. The .NET SDK for Windows contains the two runtimes.

The session runs on .NET. It does not run on .NET Framework.

## Install

Install F# Interactive (Modern) from the
[Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=majocha.FSharpInteractiveModern).
You can also install it in Visual Studio:

1. Click Extensions > Manage Extensions.
2. Search for "F# Interactive (Modern)".
3. Click **Install**, and then restart Visual Studio.

Visual Studio updates the extension when a new release comes out.

The latest build (each change, before a release) is on the
[Open VSIX Gallery](https://www.vsixgallery.com/extension/FSharp.Interactive.Modern.8c4e2a71-5f3b-4d9e-a6c0-1b2d3e4f5a60).

## Open the window

Do one of these steps:

- Press Ctrl+Alt+F.
- Click View > Other Windows > **F# Interactive (Modern)**.

The extension replaces the built-in F# Interactive. Alt+Enter, Alt+', Ctrl+Alt+F and Debug In Interactive
use this window. To use the built-in window again, turn off "Replace the built-in F# Interactive" in the
[settings](settings.md).

## Run your first code

1. Type `let xs = [ 1..10 ]` in the input box at the bottom of the window.
2. Press Shift+Enter.

The transcript shows a new cell with the result `val xs: int list = [1; 2; 3; ...]`.

3. Type `xs |> List.sum` and press Shift+Enter.

The session keeps `xs`, so the next cell can use it.

## Run code from a script

1. Open an `.fsx` file.
2. Put the caret in a declaration, for example a `let`.
3. Press Alt+Enter.

The window runs the declaration, and the result shows at the end of the code in the editor. The caret
goes to the next declaration, so you can press Alt+Enter again.

To run all the script, right-click in the editor and click **Run Script in F# Interactive**.

## Next steps

- Split a script into parts that you can run one at a time: [Cells in scripts](script-cells.md).
- Use the transcript as a notebook: [Notebook mode](notebook-mode.md).
- Stop on breakpoints in your script: [Debugging](debugging.md).
- Use the code of your projects: [Projects and packages](projects-and-packages.md).
