/// Type names as F# writes them, for values that only have a System.Type: rows of expanded
/// values and table columns. Top-level bindings use the compiler's own FSharpType instead.
module internal FSharp.Interactive.Host.TypeNames

open System
open System.Text.RegularExpressions
open Microsoft.FSharp.Reflection
open FSharp.Interactive.Host.TypePatterns

let private abbreviations =
    dict
        [
            typeof<int>, "int"
            typeof<int64>, "int64"
            typeof<int16>, "int16"
            typeof<sbyte>, "sbyte"
            typeof<byte>, "byte"
            typeof<uint16>, "uint16"
            typeof<uint32>, "uint"
            typeof<uint64>, "uint64"
            typeof<float>, "float"
            typeof<float32>, "float32"
            typeof<decimal>, "decimal"
            typeof<bool>, "bool"
            typeof<char>, "char"
            typeof<string>, "string"
            typeof<obj>, "obj"
            typeof<unit>, "unit"
            typeof<bigint>, "bigint"
            typeof<nativeint>, "nativeint"
            typeof<unativeint>, "unativeint"
            typeof<exn>, "exn"
            typeof<Void>, "unit"
        ]

/// F# Interactive puts each submission's types in a namespace or module named FSI_0001 and so on.
let private submissionPrefix = Regex(@"^FSI_\d+[.+]", RegexOptions.Compiled)

let private stripArity (name: string) =
    match name.IndexOf '`' with
    | -1 -> name
    | i -> name.Substring(0, i)

[<return: Struct>]
let private (|Abbreviation|_|) (t: Type) =
    match abbreviations.TryGetValue t with
    | true, name -> ValueSome name
    | _ -> ValueNone

/// Generic types that F# writes with the argument first: int list.
let private postfixNames =
    dict [ typedefof<list<_>>, "list"; typedefof<option<_>>, "option"; typedefof<voption<_>>, "voption"; typedefof<ref<_>>, "ref" ]

/// Generic types that F# writes with its own name: seq<int>, not IEnumerable<int>.
let private fsharpNames =
    dict
        [
            typedefof<seq<_>>, "seq"
            typedefof<Set<_>>, "Set"
            typedefof<Map<_, _>>, "Map"
            typedefof<ResizeArray<_>>, "ResizeArray"
            typedefof<Nullable<_>>, "Nullable"
        ]

let rec format (t: Type) : string =
    match t with
    | null -> "obj"
    | Abbreviation name -> name
    | ArrayType ->
        let rank = t.GetArrayRank()
        let commas = String(',', rank - 1)
        $"{operand (t.GetElementType())}[{commas}]"
    | t when t.IsByRef -> $"byref<{format (t.GetElementType())}>"
    | t when t.IsPointer -> $"nativeptr<{format (t.GetElementType())}>"
    | t when t.IsGenericParameter -> $"'{t.Name}"
    | TupleType ->
        let items = FSharpType.GetTupleElements t |> Array.map operand |> String.concat " * "
        if t.IsValueType then $"struct ({items})" else items
    | FunctionType ->
        let domain, range = FSharpType.GetFunctionElements t
        $"{operand domain} -> {format range}"
    | AnonymousRecordType ->
        let fields =
            FSharpType.GetRecordFields(t, true)
            |> Array.map (fun f -> $"{f.Name}: {format f.PropertyType}")
            |> String.concat "; "

        $"{{| {fields} |}}"
    | Generic(definition, args) ->
        match postfixNames.TryGetValue definition, args with
        | (true, name), [| arg |] -> $"{operand arg} {name}"
        | _ ->
            let name =
                match fsharpNames.TryGetValue definition with
                | true, name -> name
                | _ -> baseName t

            let shown = args |> Array.map format |> String.concat ", "
            $"{name}<{shown}>"
    | t -> baseName t

/// The name without namespace, keeping the declaring types of nested ones (Outer.Inner).
and private baseName (t: Type) =
    let own = stripArity t.Name

    let name =
        match t.DeclaringType with
        | null -> own
        | outer when outer.Name.StartsWith("FSI_", StringComparison.Ordinal) -> own
        | outer when FSharpType.IsModule outer -> own
        | outer when outer.IsGenericType && not t.IsGenericType -> own
        | outer -> $"{stripArity outer.Name}.{own}"

    submissionPrefix.Replace(name, "")

/// A type inside another type: the operand of a postfix type application (`int list`), a tuple
/// element or a function's domain. Functions and reference tuples need parentheses.
and private operand (t: Type) =
    if FSharpType.IsFunction t || (FSharpType.IsTuple t && not t.IsValueType) then
        $"({format t})"
    else
        format t
