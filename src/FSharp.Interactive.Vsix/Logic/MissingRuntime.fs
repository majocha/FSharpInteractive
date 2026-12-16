/// A clear message when the host cannot start because a .NET runtime is not installed. The host
/// needs the .NET runtime and the .NET Desktop Runtime (it targets net10.0-windows). When one of
/// them is missing, dotnet.exe writes a long text to stderr. This module finds the runtime and the
/// download link in that text.
module FSharp.Interactive.Logic.MissingRuntime

open System
open System.Text.RegularExpressions

/// A runtime that is not installed, and where to get it.
type Missing =
    {
        /// One line for the user, for example "The .NET Desktop Runtime 10.0 (x64) is not installed."
        Text: string
        Download: string
    }

/// The general download page.
let defaultDownload = "https://dotnet.microsoft.com/download/dotnet"

/// The name that the download page uses for a shared framework.
let displayName (framework: string) =
    match framework with
    | "Microsoft.NETCore.App" -> ".NET Runtime"
    | "Microsoft.WindowsDesktop.App" -> ".NET Desktop Runtime"
    | "Microsoft.AspNetCore.App" -> "ASP.NET Core Runtime"
    | other -> other

// .NET 7 and later: "Framework: 'Microsoft.NETCore.App', version '10.0.0' (x64)".
// .NET 6: "The framework 'Microsoft.NETCore.App', version '10.0.0' (x64) was not found."
let private frameworkLine =
    Regex(@"framework:? '(?<name>[^']+)', version '(?<version>[^']+)'(?: \((?<arch>[^)]+)\))?", RegexOptions.IgnoreCase)

// The window opens the link, and the link comes from the output of a process: so only this link.
let private downloadLine =
    Regex(@"https://aka\.ms/dotnet-core-applaunch\?\S+", RegexOptions.IgnoreCase)

/// The missing runtime in the stderr of dotnet.exe. None when the text tells of a different error.
let parse (errors: string) =
    if String.IsNullOrEmpty errors then
        None
    else
        let framework = frameworkLine.Match errors

        if not framework.Success then
            None
        else
            let version = framework.Groups["version"].Value
            // The host rolls forward to a newer major version, so major.minor is enough.
            let short =
                match version.Split('.') with
                | parts when parts.Length >= 2 -> parts[0] + "." + parts[1]
                | _ -> version

            let arch =
                match framework.Groups["arch"].Value with
                | "" -> ""
                | a -> $" ({a})"

            let download =
                match downloadLine.Match errors with
                | m when m.Success -> m.Value
                | _ -> defaultDownload

            let name = displayName framework.Groups["name"].Value

            Some
                {
                    Text = $"The {name} {short}{arch} is not installed. Install it, then run the code again."
                    Download = download
                }

/// No dotnet.exe at all.
let noDotnet =
    {
        // The .NET SDK for Windows contains the two runtimes that the host needs.
        Text = "Cannot find dotnet.exe. Install the .NET SDK 10.0 or newer, then run the code again."
        Download = defaultDownload
    }
