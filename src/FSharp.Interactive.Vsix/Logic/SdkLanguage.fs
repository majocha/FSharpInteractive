/// The F# language version of the .NET SDK that global.json selects for the session's folder.
/// The session gets this version with --langversion, so that code which runs in F# Interactive
/// also compiles in `dotnet build`. The host's compiler can be newer than the SDK's compiler.
module FSharp.Interactive.Logic.SdkLanguage

open System
open System.IO

/// What the SDK of a folder tells about itself.
type Sdk =
    /// `dotnet --version` and the default of `dotnet fsi --langversion:?`.
    | Found of version: string * language: string
    /// `dotnet --version` failed, for example because global.json names an SDK that is not installed.
    | Missing of message: string
    /// No dotnet.exe, a time-out or output that the window cannot read.
    | Unknown

/// The arguments for the session and the text that the window shows about them.
type Choice =
    {
        Arguments: string[]
        /// The language version that the arguments give, for example "10.0".
        Language: string option
        /// Added to "Session started": the session uses the language of an older SDK.
        Note: string option
        /// A warning notice (text, detail): the SDK is missing, or it is newer than the host.
        Warning: (string * string) option
    }

let private none = { Arguments = [||]; Language = None; Note = None; Warning = None }

/// The default language version in the output of `dotnet fsi --langversion:?`, for example "10.0"
/// from the line "10.0 (Default)".
let parseDefault (output: string) : string option =
    match output with
    | null -> None
    | text ->
        text.Split([| '\r'; '\n'; ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.pairwise
        |> Array.tryPick (fun (version, mark) ->
            if mark.Equals("(Default)", StringComparison.OrdinalIgnoreCase) then Some version else None)

/// The SDK version in the output of `dotnet --version`: the last line that starts with a digit.
/// The first use of an SDK can write a welcome text before it.
let parseVersion (output: string) : string option =
    match output with
    | null -> None
    | text ->
        text.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.map _.Trim()
        |> Array.filter (fun line -> line.Length > 0 && Char.IsDigit line[0] && not (line.Contains " "))
        |> Array.tryLast

/// The first line of the error of `dotnet --version` that tells the cause.
let missingMessage (output: string) =
    let lines =
        (if isNull output then "" else output).Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.map _.Trim()

    lines
    |> Array.tryFind (fun line -> line.StartsWith("Requested SDK version", StringComparison.OrdinalIgnoreCase))
    |> Option.orElse (lines |> Array.tryFind (fun line -> line.IndexOf("SDK", StringComparison.Ordinal) >= 0))
    |> Option.defaultValue "dotnet --version failed."

/// What the commands tell about the SDK, and whether the answer is good for the next starts too.
/// `version` and `languages` are the exit code and the output of `dotnet --version` and
/// `dotnet fsi --langversion:?`, or None after a time-out. A missing SDK and a time-out are not kept:
/// the user can install the SDK and then use Reset.
let ofOutputs (version: (int * string) option) (languages: (int * string) option) : struct (Sdk * bool) =
    match version, languages with
    | Some(0, v), Some(_, l) ->
        match parseVersion v, parseDefault l with
        | Some v, Some l -> struct (Found(v, l), true)
        // An SDK without a default in its list gives the same answer each time.
        | _ -> struct (Unknown, true)
    | Some(code, v), _ when code <> 0 -> struct (Missing(missingMessage v), false)
    | _ -> struct (Unknown, false)

/// The global.json that applies to a folder: the nearest one in the folder or above it.
let findGlobalJson (directory: string) : string option =
    let rec search (folder: DirectoryInfo) =
        match folder with
        | null -> None
        | folder ->
            let candidate = Path.Combine(folder.FullName, "global.json")
            if File.Exists candidate then Some candidate else search folder.Parent

    if String.IsNullOrWhiteSpace directory || not (Directory.Exists directory) then
        None
    else
        try search (DirectoryInfo directory) with _ -> None

/// True when the arguments already give a language version: the user's choice wins.
let hasLanguageArgument (arguments: string[]) =
    arguments
    |> Array.exists (fun a -> a.TrimStart('-', '/').StartsWith("langversion", StringComparison.OrdinalIgnoreCase))

let private major (version: string) =
    match Version.TryParse version with
    | true, v -> Some v.Major
    | _ -> None

/// The arguments and the text for a session. `hostLanguage` is the language version of the host's
/// compiler, for example "11.0". The SDK language is given to the session only when it is older:
/// a version that the host's compiler does not know stops the session at startup.
let choose (arguments: string[]) (hostLanguage: string) (sdk: Sdk) : Choice =
    match sdk with
    | _ when hasLanguageArgument arguments -> none
    | Unknown -> none
    | Missing message ->
        { none with
            Warning =
                Some(
                    $"The .NET SDK that global.json names is not installed. The session uses F# {hostLanguage}.",
                    message
                )
        }
    | Found(version, language) ->
        match major language, major hostLanguage with
        | Some s, Some h when s < h ->
            { none with
                Arguments = [| $"--langversion:{language}" |]
                Language = Some language
                Note = Some $"F# {language} of SDK {version}"
            }
        | Some s, Some h when s > h ->
            { none with
                Warning =
                    Some(
                        $"The .NET SDK {version} has F# {language}. The session has F# {hostLanguage}.",
                        "Update F# Interactive (Modern) to get the newer F# language in the session."
                    )
            }
        | _ -> none
