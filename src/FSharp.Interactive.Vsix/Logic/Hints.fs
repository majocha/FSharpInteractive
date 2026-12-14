/// A line of help under an error whose cause is known, and that the message does not explain.
module FSharp.Interactive.Logic.Hints

open System

let private has (text: string) (message: string) = message.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0

// FS0998 for a `#r "key: ..."` whose dependency manager the session does not have.
let private unregisteredManager = Text.RegularExpressions.Regex("Package manager key '([^']+)' was not registered")

let private managerHint (key: string) =
    let setting =
        "add --compilertool:<folder> to the setting \"More F# Interactive options\" (Tools > Options > Languages > F# > F# Interactive (Modern)), and reset the session"

    if key.Equals("paket", StringComparison.OrdinalIgnoreCase) then
        $"#r \"paket:\" needs the Paket dependency manager. Get the FSharp.DependencyManager.Paket package, {setting}. The <folder> is lib\\netstandard2.0 of that package. Paket also needs the paket tool: run 'dotnet tool install paket' in the folder of the script."
    else
        $"#r \"{key}:\" needs the dependency manager of '{key}'. To use it, {setting}. The <folder> is the folder of the dependency manager's DLL."

/// The hint for a diagnostic's message, if there is one.
let forMessage (message: string) : string option =
    match message with
    | null -> None
    | m when unregisteredManager.IsMatch m -> Some(managerHint (unregisteredManager.Match m).Groups[1].Value)
    | m when (has "401" m && has "Unauthorized" m) || (has "403" m && has "Forbidden" m) || has "NU1301" m && (has "401" m || has "credential" m) ->
        Some
            "The package feed needs a sign-in. #r \"nuget:\" restores without prompts, so sign in once outside: install the Azure Artifacts Credential Provider (or the one for your feed) and run 'dotnet restore --interactive' on a project that uses the feed. Then reset the session."
    | m when has "compilation unit 'WindowsBase'" m ->
        Some
            "WPF does not work in F# Interactive: it always references the small WindowsBase of .NET, and a #r of WPF's WindowsBase does not replace it. WinForms works."
    | _ -> None
