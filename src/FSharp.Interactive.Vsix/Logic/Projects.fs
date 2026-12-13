/// Loading a project's build into F# Interactive: its NuGet packages as `#r "nuget: ..."`, and its
/// output as `#r` of a private copy, so the session does not lock the files that the next build writes.
module FSharp.Interactive.Logic.Projects

open System
open System.IO
open System.Reflection.Metadata
open System.Reflection.PortableExecutable
open System.Xml.Linq

type PackageReference = { Name: string; Version: string }

let private attr (e: XElement) (name: string) =
    match e.Attribute(XName.Get name) with
    | null ->
        // <PackageReference Include="X"><Version>1.0</Version></PackageReference>
        match e.Element(XName.Get name) with
        | null -> null
        | child -> child.Value.Trim()
    | a -> a.Value.Trim()

/// Elements by local name: SDK projects have no namespace, old ones have the MSBuild namespace.
let private elements (doc: XDocument) (name: string) =
    doc.Descendants() |> Seq.filter (fun e -> e.Name.LocalName = name)

/// The versions in the nearest Directory.Packages.props above the project (central package management).
let centralVersions (projectPath: string) =
    let rec find (dir: DirectoryInfo) =
        if isNull dir then None
        else
            let file = Path.Combine(dir.FullName, "Directory.Packages.props")
            if File.Exists file then Some file else find dir.Parent

    match find (FileInfo(projectPath).Directory) with
    | None -> Map.empty
    | Some file ->
        elements (XDocument.Load file) "PackageVersion"
        |> Seq.choose (fun e ->
            match attr e "Include", attr e "Version" with
            | null, _
            | _, null -> None
            | name, version -> Some(name.ToLowerInvariant(), version))
        |> Map.ofSeq

/// The project's direct package references, without FSharp.Core (the session has its own) and
/// without development-only packages (PrivateAssets="all": analyzers, build tools).
let packageReferences (projectXml: string) (central: Map<string, string>) =
    let doc = XDocument.Parse projectXml

    [
        for e in elements doc "PackageReference" do
            let name = attr e "Include"
            let privateAssets = attr e "PrivateAssets"

            if not (String.IsNullOrEmpty name)
               && not (String.Equals(name, "FSharp.Core", StringComparison.OrdinalIgnoreCase))
               && not (String.Equals(privateAssets, "all", StringComparison.OrdinalIgnoreCase)) then
                let version =
                    match attr e "VersionOverride", attr e "Version" with
                    | v, _ when not (String.IsNullOrEmpty v) -> v
                    | _, v when not (String.IsNullOrEmpty v) -> v
                    | _ -> central |> Map.tryFind (name.ToLowerInvariant()) |> Option.defaultValue null

                yield { Name = name; Version = version }
    ]
    |> List.distinctBy (fun p -> p.Name.ToLowerInvariant())

/// The assembly name of a project: <AssemblyName>, else the project file's name.
let assemblyName (projectPath: string) (projectXml: string) =
    let doc = XDocument.Parse projectXml

    match elements doc "AssemblyName" |> Seq.map (fun e -> e.Value.Trim()) |> Seq.tryFind (fun v -> v <> "" && not (v.Contains "$(")) with
    | Some name -> name
    | None -> Path.GetFileNameWithoutExtension projectPath

/// The full paths of the projects that a project references (<ProjectReference>).
let projectReferences (projectPath: string) (projectXml: string) =
    let directory = Path.GetDirectoryName projectPath
    let doc = XDocument.Parse projectXml

    [
        for e in elements doc "ProjectReference" do
            match attr e "Include" with
            | null
            | "" -> ()
            | reference ->
                let path =
                    reference
                        .Replace("$(MSBuildThisFileDirectory)", directory + "\\")
                        .Replace("$(MSBuildProjectDirectory)", directory)

                if not (path.Contains "$(") then
                    yield Path.GetFullPath(Path.Combine(directory, path))
    ]
    |> List.distinctBy (fun p -> p.ToLowerInvariant())

/// The project and every project that it references, directly or not: each one after the projects
/// it needs, so that `#r` sees an assembly's dependencies first. `read` gives a project's XML, or
/// null for a project that it cannot read (it is left out).
let dependencyOrder (projectPath: string) (read: string -> string) =
    let visited = Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
    let order = Collections.Generic.List<string * string>()

    let rec visit (path: string) =
        if visited.Add path then
            match read path with
            | null -> ()
            | xml ->
                for reference in projectReferences path xml do
                    visit reference

                order.Add((path, xml))

    visit (Path.GetFullPath projectPath)
    List.ofSeq order

/// The FSharp.Core version that an assembly was compiled against; None when it does not use it.
let referencedFSharpCore (assemblyPath: string) =
    try
        use stream = File.OpenRead assemblyPath
        use pe = new PEReader(stream)
        let metadata = pe.GetMetadataReader()

        metadata.AssemblyReferences
        |> Seq.map metadata.GetAssemblyReference
        |> Seq.tryFind (fun r -> metadata.GetString r.Name = "FSharp.Core")
        |> Option.map _.Version
    with _ ->
        None

/// The assembly needs a newer FSharp.Core than the session has (major and minor).
let needsNewerFSharpCore (session: Version) (needed: Version) =
    needed.Major > session.Major || (needed.Major = session.Major && needed.Minor > session.Minor)

/// The code that loads the project: packages first, then the copies of the assemblies, each after
/// the ones it needs.
let loadCode (projectName: string) (packages: PackageReference list) (assemblies: string list) =
    [
        yield $"// {projectName}: its packages and a copy of its build output (the build can run again)."
        for p in packages do
            if String.IsNullOrEmpty p.Version || p.Version.Contains "$(" then
                yield $"#r \"nuget: {p.Name}\""
            else
                yield $"#r \"nuget: {p.Name}, {p.Version}\""
        for assembly in assemblies do
            yield $"#r @\"{assembly}\""
    ]
    |> String.concat Environment.NewLine

/// Copies the output folder to `root\<name>\<time>` and returns the copy's folder. Removes older
/// copies that no session holds any more.
let shadowCopy (root: string) (projectName: string) (outputDirectory: string) =
    let parent = Path.Combine(root, projectName)
    let target = Path.Combine(parent, DateTime.Now.ToString "yyyyMMdd-HHmmss-fff")

    for source in Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories) do
        let relative = source.Substring(outputDirectory.TrimEnd('\\', '/').Length + 1)
        let destination = Path.Combine(target, relative)
        Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
        File.Copy(source, destination, true)

    for old in Directory.EnumerateDirectories parent do
        if not (String.Equals(old, target, StringComparison.OrdinalIgnoreCase)) then
            // A copy that a session still uses is locked: it stays until the next time.
            try Directory.Delete(old, true) with _ -> ()

    target
