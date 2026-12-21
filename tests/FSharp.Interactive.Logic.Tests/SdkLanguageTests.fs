module FSharp.Interactive.Logic.Tests.SdkLanguageTests

open System.IO
open Xunit
open FSharp.Interactive.Logic.SdkLanguage

[<Fact>]
let ``the default language comes from the list of the SDK's compiler`` () =
    // dotnet fsi --langversion:? of SDK 10.0.405: its compiler knows 11.0, but its default is 10.0.
    let output = "Supported language versions:\r\npreview\r\ndefault\r\nlatest\r\nlatestmajor\r\n4.6\r\n4.7\r\n5.0\r\n6.0\r\n7.0\r\n8.0\r\n9.0\r\n10.0 (Default)\r\n11.0\r\n"
    Assert.Equal(Some "10.0", parseDefault output)
    Assert.Equal(None, parseDefault "Supported language versions:\npreview\n")
    Assert.Equal(None, parseDefault null)

[<Fact>]
let ``the SDK version is the last version line, after a welcome text`` () =
    Assert.Equal(Some "10.0.405", parseVersion "10.0.405\r\n")
    Assert.Equal(Some "11.0.100-rc.1.26425.128", parseVersion "Welcome to .NET 11.0!\n---------------------\nSDK Version: 11.0.100-rc.1.26425.128\n\n11.0.100-rc.1.26425.128\n")
    Assert.Equal(None, parseVersion "")

[<Fact>]
let ``a missing SDK gives the requested version`` () =
    let output =
        "The command could not be loaded, possibly because:\n  * You intended to execute a .NET SDK command:\n      A compatible .NET SDK was not found.\n\nRequested SDK version: 12.0.100\nglobal.json file: C:\\repo\\global.json\n"

    Assert.Equal("Requested SDK version: 12.0.100", missingMessage output)

[<Fact>]
let ``only an answer that cannot change is kept`` () =
    let languages = Some(0, "9.0\n10.0 (Default)\n")
    Assert.Equal(struct (Found("10.0.405", "10.0"), true), ofOutputs (Some(0, "10.0.405\n")) languages)
    Assert.Equal(struct (Unknown, true), ofOutputs (Some(0, "10.0.405\n")) (Some(1, "unknown option")))
    // The user can install the SDK and then use Reset.
    let missing = "A compatible .NET SDK was not found.\nRequested SDK version: 12.0.100\n"
    Assert.Equal(struct (Missing "Requested SDK version: 12.0.100", false), ofOutputs (Some(145, missing)) None)
    // Time-outs. The SDK is there when `dotnet --version` gave a version.
    Assert.Equal(struct (Unknown, false), ofOutputs (Some(0, "10.0.405\n")) None)
    Assert.Equal(struct (Unknown, false), ofOutputs None languages)

[<Fact>]
let ``an older SDK sets the language of the session`` () =
    let choice = choose [| "--debug+" |] "11.0" (Found("10.0.405", "10.0"))
    Assert.Equal<string[]>([| "--langversion:10.0" |], choice.Arguments)
    Assert.Equal(Some "10.0", choice.Language)
    Assert.Equal(Some "F# 10.0 of SDK 10.0.405", choice.Note)
    Assert.Equal(None, choice.Warning)

[<Fact>]
let ``the same SDK language changes nothing`` () =
    let choice = choose [||] "11.0" (Found("11.0.101", "11.0"))
    Assert.Empty choice.Arguments
    Assert.Equal(None, choice.Note)
    Assert.Equal(None, choice.Warning)

[<Fact>]
let ``a newer SDK gives a warning and no argument`` () =
    // The host's compiler does not know F# 12.0: --langversion:12.0 would stop the session.
    let choice = choose [||] "11.0" (Found("12.0.100", "12.0"))
    Assert.Empty choice.Arguments
    Assert.Contains("F# 12.0", fst choice.Warning.Value)

[<Fact>]
let ``the user's language version wins`` () =
    for argument in [ "--langversion:latest"; "--langversion:preview"; "/langversion:9.0" ] do
        let choice = choose [| argument |] "11.0" (Found("8.0.428", "8.0"))
        Assert.Empty choice.Arguments
        Assert.Equal(None, choice.Note)

[<Fact>]
let ``a missing SDK gives a warning and no argument`` () =
    let choice = choose [||] "11.0" (Missing "Requested SDK version: 12.0.100")
    Assert.Empty choice.Arguments
    Assert.Equal("Requested SDK version: 12.0.100", snd choice.Warning.Value)
    Assert.Equal(choose [||] "11.0" Unknown, { Arguments = [||]; Language = None; Note = None; Warning = None })

[<Fact>]
let ``global json is found in the folder or above it`` () =
    let root = Path.Combine(Path.GetTempPath(), "fsi-sdk-" + System.Guid.NewGuid().ToString("N"))
    let inner = Path.Combine(root, "a", "b")
    Directory.CreateDirectory inner |> ignore

    try
        let file = Path.Combine(root, "global.json")
        File.WriteAllText(file, "{}")
        Assert.Equal(Some file, findGlobalJson inner)
        Assert.Equal(None, findGlobalJson (Path.Combine(root, "missing")))
    finally
        Directory.Delete(root, true)
