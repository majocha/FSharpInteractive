module FSharp.Interactive.Logic.Tests.MissingRuntimeTests

open Xunit
open FSharp.Interactive.Logic.MissingRuntime

// The stderr of dotnet.exe (.NET 11 host) when the Desktop Runtime 10 is not installed.
let private desktopMissing =
    "You must install or update .NET to run this application.\r\n\r\nApp: C:\\ext\\Host\\FSharp.Interactive.Host.dll\r\nArchitecture: x64\r\nFramework: 'Microsoft.WindowsDesktop.App', version '10.0.0' (x64)\r\n.NET location: C:\\Program Files\\dotnet\\\r\n\r\nThe following frameworks were found:\r\n  8.0.34 at [C:\\Program Files\\dotnet\\shared\\Microsoft.WindowsDesktop.App]\r\n\r\nLearn more:\r\nhttps://aka.ms/dotnet/app-launch-failed\r\n\r\nTo install missing framework, download:\r\nhttps://aka.ms/dotnet-core-applaunch?framework=Microsoft.WindowsDesktop.App&framework_version=10.0.0&arch=x64&rid=win-x64&os=win10\r\n"

[<Fact>]
let ``a missing Desktop Runtime gives its name, version and download link`` () =
    let missing = parse desktopMissing |> Option.get
    Assert.Equal("The .NET Desktop Runtime 10.0 (x64) is not installed. Install it, then run the code again.", missing.Text)
    Assert.Equal("https://aka.ms/dotnet-core-applaunch?framework=Microsoft.WindowsDesktop.App&framework_version=10.0.0&arch=x64&rid=win-x64&os=win10", missing.Download)

[<Fact>]
let ``the older text of the .NET 6 host`` () =
    let errors =
        "It was not possible to find any compatible framework version\nThe framework 'Microsoft.NETCore.App', version '10.0.0' (x64) was not found.\n  - The following frameworks were found:\n      6.0.36 at [C:\\Program Files\\dotnet\\shared\\Microsoft.NETCore.App]\n"

    let missing = parse errors |> Option.get
    Assert.StartsWith("The .NET Runtime 10.0 (x64) is not installed.", missing.Text)
    // No link in the text: the general download page.
    Assert.Equal(defaultDownload, missing.Download)

[<Fact>]
let ``other start errors are not a missing runtime`` () =
    Assert.Equal(None, parse "Unhandled exception. System.IO.FileNotFoundException: Could not load file or assembly 'FSharp.Core'")
    Assert.Equal(None, parse "")
    Assert.Equal(None, parse null)

[<Fact>]
let ``only a link to the .NET download page is used`` () =
    let errors = desktopMissing.Replace("https://aka.ms/dotnet-core-applaunch?", "https://example.com/download?")
    Assert.Equal(defaultDownload, (parse errors |> Option.get).Download)
