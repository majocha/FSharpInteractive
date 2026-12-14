module FSharp.Interactive.Logic.Tests.HintsTests

open Xunit
open FSharp.Interactive.Logic.Hints

[<Fact>]
let ``a feed that needs a sign-in gets a hint`` () =
    let message = "error NU1301: Unable to load the service index for source https://pkgs.dev.azure.com/x/_packaging/y/nuget/v3/index.json.\n Response status code does not indicate success: 401 (Unauthorized)."
    Assert.Contains("sign-in", (forMessage message).Value)

[<Fact>]
let ``WPF's WindowsBase error gets a hint`` () =
    let message = "The module/namespace 'System.Windows' from compilation unit 'WindowsBase' did not contain the namespace, module or type 'DependencyObject'"
    Assert.Contains("WPF", (forMessage message).Value)

[<Fact>]
let ``other errors get no hint`` () =
    Assert.Equal(None, forMessage "The value or constructor 'x' is not defined.")
    Assert.Equal(None, forMessage null)

[<Fact>]
let ``a dependency manager that the session does not have gets a hint`` () =
    let message key =
        $"Package manager key '{key}' was not registered in [C:\\dotnet\\FSharp], []. Currently registered: nuget. You can provide extra path(s) by passing '--compilertool:<extensionsfolder>' to the command line."

    let paket = (forMessage (message "paket")).Value
    Assert.Contains("FSharp.DependencyManager.Paket", paket)
    Assert.Contains("More F# Interactive options", paket)
    Assert.Contains("dotnet tool install paket", paket)
    let other = (forMessage (message "conda")).Value
    Assert.Contains("#r \"conda:\"", other)
    Assert.DoesNotContain("Paket", other)
