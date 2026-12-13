module FSharp.Interactive.Logic.Tests.ProjectsTests

open System
open System.IO
open Xunit
open FSharp.Interactive.Logic.Projects

[<Fact>]
let ``package references skip FSharp.Core and development-only packages`` () =
    let xml =
        """<Project Sdk="Microsoft.NET.Sdk">
             <ItemGroup>
               <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
               <PackageReference Include="FSharp.Core" Version="9.0.0" />
               <PackageReference Include="Analyzer" Version="1.0.0" PrivateAssets="all" />
               <PackageReference Include="Child"><Version>2.0.0</Version></PackageReference>
               <PackageReference Include="Over" VersionOverride="3.0.0" />
               <PackageReference Include="Central" />
               <PackageReference Include="Floating" />
             </ItemGroup>
           </Project>"""

    let refs = packageReferences xml (Map [ "central", "4.0.0" ])

    Assert.Equal<PackageReference list>(
        [ { Name = "Newtonsoft.Json"; Version = "13.0.3" }
          { Name = "Child"; Version = "2.0.0" }
          { Name = "Over"; Version = "3.0.0" }
          { Name = "Central"; Version = "4.0.0" }
          { Name = "Floating"; Version = null } ],
        refs
    )

[<Fact>]
let ``old projects with the MSBuild namespace work too`` () =
    let xml =
        """<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
             <ItemGroup><PackageReference Include="A" Version="1.0" /></ItemGroup>
           </Project>"""

    Assert.Equal<PackageReference list>([ { Name = "A"; Version = "1.0" } ], packageReferences xml Map.empty)

[<Fact>]
let ``load code references packages, then the assembly`` () =
    let code = loadCode "Lib" [ { Name = "A"; Version = "1.0" }; { Name = "B"; Version = null }; { Name = "C"; Version = "$(CVersion)" } ] [ @"C:\copy\Lib.dll" ]
    let lines = code.Split([| Environment.NewLine |], StringSplitOptions.None)
    Assert.Equal(5, lines.Length)
    Assert.StartsWith("// Lib:", lines[0])
    Assert.Equal("#r \"nuget: A, 1.0\"", lines[1])
    Assert.Equal("#r \"nuget: B\"", lines[2])
    Assert.Equal("#r \"nuget: C\"", lines[3])
    Assert.Equal("#r @\"C:\\copy\\Lib.dll\"", lines[4])

[<Fact>]
let ``central versions come from the nearest Directory.Packages.props`` () =
    let root = Path.Combine(Path.GetTempPath(), "fsi-projects-" + Guid.NewGuid().ToString "N")
    let project = Path.Combine(root, "src", "App", "App.fsproj")
    Directory.CreateDirectory(Path.GetDirectoryName project) |> ignore
    File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), """<Project><ItemGroup><PackageVersion Include="Pkg" Version="5.0.1" /></ItemGroup></Project>""")
    File.WriteAllText(project, "<Project />")

    try
        Assert.Equal<Map<string, string>>(Map [ "pkg", "5.0.1" ], centralVersions project)
    finally
        Directory.Delete(root, true)

[<Fact>]
let ``shadow copies keep subfolders and remove older copies`` () =
    let root = Path.Combine(Path.GetTempPath(), "fsi-shadow-" + Guid.NewGuid().ToString "N")
    let output = Path.Combine(root, "bin")
    Directory.CreateDirectory(Path.Combine(output, "runtimes")) |> ignore
    File.WriteAllText(Path.Combine(output, "Lib.dll"), "a")
    File.WriteAllText(Path.Combine(output, "runtimes", "native.dll"), "b")

    try
        let first = shadowCopy (Path.Combine(root, "copies")) "Lib" output
        Threading.Thread.Sleep 5
        let second = shadowCopy (Path.Combine(root, "copies")) "Lib" output
        Assert.True(File.Exists(Path.Combine(second, "Lib.dll")))
        Assert.True(File.Exists(Path.Combine(second, "runtimes", "native.dll")))
        Assert.False(Directory.Exists first)
    finally
        Directory.Delete(root, true)

let private project (references: string list) (extra: string) =
    let items = references |> List.map (fun r -> $"<ProjectReference Include=\"{r}\" />") |> String.concat ""
    $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{extra}</PropertyGroup><ItemGroup>{items}</ItemGroup></Project>"

[<Fact>]
let ``dependencies come before the projects that need them`` () =
    // App -> Core, App -> Data -> Core, Data -> Missing (cannot be read)
    let files =
        dict
            [ @"C:\s\App\App.fsproj", project [ @"..\Core\Core.fsproj"; @"..\Data\Data.fsproj" ] ""
              @"C:\s\Data\Data.fsproj", project [ @"$(MSBuildThisFileDirectory)..\Core\Core.fsproj"; @"..\Missing\Missing.csproj" ] ""
              @"C:\s\Core\Core.fsproj", project [] "<AssemblyName>My.Core</AssemblyName>" ]

    let read path = match files.TryGetValue path with | true, xml -> xml | _ -> null
    let order = dependencyOrder @"C:\s\App\App.fsproj" read
    Assert.Equal<string list>([ @"C:\s\Core\Core.fsproj"; @"C:\s\Data\Data.fsproj"; @"C:\s\App\App.fsproj" ], List.map fst order)
    Assert.Equal("My.Core", assemblyName @"C:\s\Core\Core.fsproj" (snd order[0]))
    Assert.Equal("Data", assemblyName @"C:\s\Data\Data.fsproj" (snd order[1]))

[<Fact>]
let ``a cycle does not loop`` () =
    let files = dict [ @"C:\s\A.fsproj", project [ "B.fsproj" ] ""; @"C:\s\B.fsproj", project [ "A.fsproj" ] "" ]
    let order = dependencyOrder @"C:\s\A.fsproj" (fun p -> match files.TryGetValue p with | true, x -> x | _ -> null)
    Assert.Equal<string list>([ @"C:\s\B.fsproj"; @"C:\s\A.fsproj" ], List.map fst order)

[<Fact>]
let ``this assembly's FSharp.Core reference is read from its metadata`` () =
    let version = referencedFSharpCore (typeof<PackageReference>.Assembly.Location)
    Assert.True(version.IsSome)
    Assert.Equal(None, referencedFSharpCore (typeof<obj>.Assembly.Location))

[<Fact>]
let ``only a newer major or minor FSharp.Core is a problem`` () =
    Assert.True(needsNewerFSharpCore (Version(9, 0, 0, 0)) (Version(10, 0, 0, 0)))
    Assert.True(needsNewerFSharpCore (Version(10, 0, 0, 0)) (Version(10, 1, 0, 0)))
    Assert.False(needsNewerFSharpCore (Version(10, 0, 0, 0)) (Version(10, 0, 5, 0)))
    Assert.False(needsNewerFSharpCore (Version(10, 0, 0, 0)) (Version(8, 0, 0, 0)))
