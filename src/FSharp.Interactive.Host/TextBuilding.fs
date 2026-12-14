/// StringBuilder members that return unit, for code that builds text step by step: `sb.Add x`
/// in place of `sb.Append x |> ignore`.
[<AutoOpen>]
module internal FSharp.Interactive.Host.TextBuilding

open System.Text

type StringBuilder with

    member sb.Add(text: string) = sb.Append text |> ignore
    member sb.Add(c: char) = sb.Append c |> ignore
