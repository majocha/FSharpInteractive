/// A line of help under an error whose cause is known, and that the message does not explain.
module FSharp.Interactive.Logic.Hints

open System

let private has (text: string) (message: string) = message.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0

/// The hint for a diagnostic's message, if there is one.
let forMessage (message: string) : string option =
    match message with
    | null -> None
    | m when (has "401" m && has "Unauthorized" m) || (has "403" m && has "Forbidden" m) || has "NU1301" m && (has "401" m || has "credential" m) ->
        Some
            "The package feed needs a sign-in. #r \"nuget:\" restores without prompts, so sign in once outside: install the Azure Artifacts Credential Provider (or the one for your feed) and run 'dotnet restore --interactive' on a project that uses the feed. Then reset the session."
    | m when has "compilation unit 'WindowsBase'" m ->
        Some
            "WPF does not work in F# Interactive: it always references the small WindowsBase of .NET, and a #r of WPF's WindowsBase does not replace it. WinForms works."
    | _ -> None
