/// Files dropped on the F# Interactive window: what the input gets for each.
module FSharp.Interactive.Logic.Drop

open System
open System.IO
open System.Text

type Action =
    /// Text for the input box.
    | Insert of text: string
    /// A project: Load into F# Interactive.
    | LoadProject of path: string

/// A path as an F# verbatim string.
let literal (path: string) = "@\"" + path.Replace("\"", "\"\"") + "\""

/// A script or source file is loaded, an assembly referenced, a project loaded; another file or a
/// folder becomes its path as a string.
let action (path: string) =
    match Path.GetExtension(path).ToLowerInvariant() with
    | ".fsx"
    | ".fs" -> Insert("#load " + literal path)
    | ".dll" -> Insert("#r " + literal path)
    | ".fsproj"
    | ".csproj"
    | ".vbproj" -> LoadProject path
    | _ -> Insert(literal path)

/// What a drop of `paths` does: the projects to load, and the text for the input (null for none).
/// Several files make one line each; paths alone (no directive) go on one line, with "; ".
let plan (paths: string[]) =
    let actions = paths |> Array.map action
    let projects = actions |> Array.choose (function LoadProject p -> Some p | _ -> None)
    let texts = actions |> Array.choose (function Insert t -> Some t | _ -> None)

    let text =
        if texts.Length = 0 then null
        elif texts |> Array.forall (fun t -> t.StartsWith "@") then
            if texts.Length = 1 then texts[0] else "[ " + String.Join("; ", texts) + " ]"
        else String.Join("\n", texts)

    projects, text

/// The paths of the items in a Solution Explorer drag (CF_VSSTGPROJECTITEMS, CF_VSREFPROJECTITEMS):
/// a DROPFILES structure with "{project guid}|project path|item path" strings.
let projectItems (data: byte[]) =
    if isNull data || data.Length < 20 then
        [||]
    else
        let start = BitConverter.ToInt32(data, 0)
        let wide = BitConverter.ToInt32(data, 16) <> 0

        if start < 20 || start >= data.Length then
            [||]
        else
            let text =
                if wide then Encoding.Unicode.GetString(data, start, data.Length - start)
                else Encoding.Default.GetString(data, start, data.Length - start)

            text.Split('\000')
            |> Array.filter (fun s -> not (String.IsNullOrWhiteSpace s))
            |> Array.map (fun s -> let parts = s.Split('|') in parts[parts.Length - 1])
            |> Array.filter (fun s -> s.Length > 0)

/// What the window says while files are dragged over it.
let describe (paths: string[]) =
    let projects, text = plan paths

    match paths with
    | [| path |] ->
        let name = Path.GetFileName path

        match action path with
        | LoadProject _ -> $"Load {name} into F# Interactive"
        | Insert t when t.StartsWith "#load" -> $"#load {name}"
        | Insert t when t.StartsWith "#r" -> $"#r {name}"
        | Insert _ -> $"Put the path of {name} in the input box"
    | _ ->
        let parts =
            [ if projects.Length > 0 then (if projects.Length = 1 then "load 1 project" else $"load {projects.Length} projects")
              if not (isNull text) then $"put {paths.Length - projects.Length} files in the input box" ]

        let sentence = String.Join(", and ", parts)
        if sentence.Length = 0 then "" else string (Char.ToUpperInvariant sentence[0]) + sentence.Substring 1
