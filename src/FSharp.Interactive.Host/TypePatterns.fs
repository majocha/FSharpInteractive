/// Active patterns over System.Type, for the code that shows values by their type (TypeNames,
/// Values). Each pattern is total on null: a null type matches none of them.
module internal FSharp.Interactive.Host.TypePatterns

open System
open Microsoft.FSharp.Reflection

/// The type is a constructed (or open) generic type with the generic definition `definition`:
/// list<int> for typedefof<list<_>>.
let isGenericOf (definition: Type) (t: Type) =
    not (isNull t) && t.IsGenericType && t.GetGenericTypeDefinition() = definition

/// The union type of a union type, or of one of its case subclasses.
let unionOf (t: Type) =
    match t with
    | null -> ValueNone
    | t when FSharpType.IsUnion(t, true) -> ValueSome t
    | t ->
        match t.BaseType with
        | null -> ValueNone
        | b when b <> typeof<obj> && FSharpType.IsUnion(b, true) -> ValueSome b
        | _ -> ValueNone

let isAnonymousRecordName (t: Type) =
    t.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal)

let (|UnitType|_|) (t: Type) = t = typeof<unit>
let (|StringType|_|) (t: Type) = t = typeof<string>

/// An exception type: exn or a subclass of it.
let (|ExceptionType|_|) (t: Type) = not (isNull t) && typeof<exn>.IsAssignableFrom t

let (|ListType|_|) (t: Type) = isGenericOf typedefof<list<_>> t
let (|OptionType|_|) (t: Type) = isGenericOf typedefof<option<_>> t
let (|MapType|_|) (t: Type) = isGenericOf typedefof<Map<_, _>> t
let (|SetType|_|) (t: Type) = isGenericOf typedefof<Set<_>> t
let (|LazyType|_|) (t: Type) = isGenericOf typedefof<Lazy<_>> t
let (|KeyValuePairType|_|) (t: Type) = isGenericOf typedefof<Collections.Generic.KeyValuePair<_, _>> t

/// A generic type: its generic definition and its type arguments.
[<return: Struct>]
let (|Generic|_|) (t: Type) =
    if not (isNull t) && t.IsGenericType then
        ValueSome(struct (t.GetGenericTypeDefinition(), t.GetGenericArguments()))
    else
        ValueNone

/// See `unionOf`.
[<return: Struct>]
let (|UnionType|_|) (t: Type) = unionOf t

let (|FunctionType|_|) (t: Type) = not (isNull t) && FSharpType.IsFunction t
let (|TupleType|_|) (t: Type) = not (isNull t) && FSharpType.IsTuple t
let (|ArrayType|_|) (t: Type) = not (isNull t) && t.IsArray

/// A record type, also one with fields that are not public.
let (|RecordType|_|) (t: Type) = not (isNull t) && FSharpType.IsRecord(t, true)

let (|AnonymousRecordType|_|) (t: Type) =
    not (isNull t) && isAnonymousRecordName t && FSharpType.IsRecord(t, true)
