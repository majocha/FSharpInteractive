/// Type names as F# writes them, for values that only have a System.Type: rows of expanded
/// values and table columns. Top-level bindings use the compiler's own FSharpType instead.
module internal FSharp.Interactive.Host.TypeNames

open System
open System.Text.RegularExpressions
open Microsoft.FSharp.Reflection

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

let isAnonymousRecord (t: Type) =
    t.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal)

let rec format (t: Type) : string =
    match t with
    | null -> "obj"
    | t when abbreviations.ContainsKey t -> abbreviations[t]
    | t when t.IsArray ->
        let rank = t.GetArrayRank()
        let commas = String(',', rank - 1)
        $"{suffixOperand (t.GetElementType())}[{commas}]"
    | t when t.IsByRef -> $"byref<{format (t.GetElementType())}>"
    | t when t.IsPointer -> $"nativeptr<{format (t.GetElementType())}>"
    | t when t.IsGenericParameter -> $"'{t.Name}"
    | t when FSharpType.IsTuple t ->
        let items = FSharpType.GetTupleElements t |> Array.map tupleOperand |> String.concat " * "
        if t.IsValueType then $"struct ({items})" else items
    | t when FSharpType.IsFunction t ->
        let domain, range = FSharpType.GetFunctionElements t
        let left = if FSharpType.IsFunction domain then $"({format domain})" else tupleOperand domain
        $"{left} -> {format range}"
    | t when isAnonymousRecord t && FSharpType.IsRecord(t, true) ->
        let fields =
            FSharpType.GetRecordFields(t, true)
            |> Array.map (fun f -> $"{f.Name}: {format f.PropertyType}")
            |> String.concat "; "

        $"{{| {fields} |}}"
    | t when t.IsGenericType ->
        let definition = t.GetGenericTypeDefinition()
        let args = t.GetGenericArguments()

        match definition with
        | d when d = typedefof<list<_>> -> $"{suffixOperand args[0]} list"
        | d when d = typedefof<option<_>> -> $"{suffixOperand args[0]} option"
        | d when d = typedefof<voption<_>> -> $"{suffixOperand args[0]} voption"
        | d when d = typedefof<ref<_>> -> $"{suffixOperand args[0]} ref"
        | d when d = typedefof<seq<_>> -> $"seq<{format args[0]}>"
        | d when d = typedefof<Set<_>> -> $"Set<{format args[0]}>"
        | d when d = typedefof<Map<_, _>> -> $"Map<{format args[0]}, {format args[1]}>"
        | d when d = typedefof<ResizeArray<_>> -> $"ResizeArray<{format args[0]}>"
        | d when d = typedefof<Nullable<_>> -> $"Nullable<{format args[0]}>"
        | _ ->
            let name = baseName t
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

/// An operand of a postfix type application (`int list`): functions and tuples need parentheses.
and private suffixOperand (t: Type) =
    if FSharpType.IsFunction t || (FSharpType.IsTuple t && not t.IsValueType) then
        $"({format t})"
    else
        format t

and private tupleOperand (t: Type) =
    if FSharpType.IsFunction t || (FSharpType.IsTuple t && not t.IsValueType) then
        $"({format t})"
    else
        format t
