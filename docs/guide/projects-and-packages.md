# Projects and packages

## Load a project

1. Right-click a project in Solution Explorer.
2. Click **Load into F# Interactive**.

The window builds the project. You can continue to work in Visual Studio during the build. When the
build is complete, the window runs a cell with these lines:

- `#r "nuget: ..."` for each package of the project.
- `#r` for a copy of the build output.

The projects that the project references also load, with their packages. Each project loads after the
projects that it needs.

The session uses a copy of the build output. So you can build the project again while the session runs.
When a loaded project builds again, the window tells you. To use the new build, load the project again.
This resets the session.

When a different build runs, the window does not start a build. Load the project again when the other
build is complete.

When an assembly needs a newer FSharp.Core than the session has, the window shows a warning.

You can also drop a project file on the window, or type this command in the Command Window:

```text
FSharpInteractive.LoadProject <name>
```

## NuGet packages

Use `#r "nuget: Name"` to reference a package, and `#r "nuget: Name, Version"` for a specific version.

```fsharp
#r "nuget: FSharp.Data"
```

### Package feeds

`#i "nuget: <source>"` adds a package source. A relative folder starts from the folder of the script. For
example, `#i "nuget: ./packages"` in a script uses the `packages` folder next to the script.

When `#r "nuget:"` fails because a feed needs a sign-in, the cell tells you how to sign in.

## Scripts and assemblies

| Directive | Effect |
| --- | --- |
| `#load "file.fsx"` | Runs a script, and makes its values available. |
| `#r "file.dll"` | References an assembly. |
| `#I "folder"` | Adds a folder to the search path for `#r` and `#load`. |

Drop an `.fsx`, `.fs` or `.dll` file on the window to get the `#load` or `#r` line. See
[The window](window.md#drop-files-on-the-window).
