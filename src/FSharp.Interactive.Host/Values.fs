/// What the window shows of a value: a one-line preview, the rows it expands to and, for
/// collections, a table. Values are kept in a registry under integer handles, so the window can
/// ask for the rows of a value it showed earlier. Expanding runs property getters, which is user
/// code: each one is guarded, and a failure becomes the row's text.
module internal FSharp.Interactive.Host.Values

open System
open System.Collections
open System.Collections.Generic
open System.Globalization
open System.Reflection
open System.Text
open Microsoft.FSharp.Reflection

open FSharp.Interactive.Protocol

/// The rest of a collection, after the rows already shown.
type private Remaining = { Items: IEnumerable; Start: int; ElementType: Type }

/// Handles for values the window may expand later. Cleared when the session restarts with the
/// process; capped, so that a long session does not keep every value it ever showed alive.
[<Sealed>]
type Registry() =
    let gate = obj ()
    let items = Dictionary<int, struct (obj * Type)>()
    let order = Queue<int>()
    // The handle of each object already registered. The variables list describes the same values
    // after each submission, and new handles each time would evict handles the window still shows.
    let handles = Dictionary<obj, int>(ReferenceEqualityComparer.Instance)
    let mutable next = 0
    let capacity = 200_000

    member _.Add(value: obj, t: Type) =
        lock gate (fun () ->
            let reusable = not (isNull value) && not (value.GetType().IsValueType)

            match (if reusable then handles.TryGetValue value else (false, 0)) with
            | true, handle when (let struct (_, known) = items[handle] in known = t) -> handle
            | _ ->
                next <- next + 1
                items[next] <- struct (value, t)
                order.Enqueue next

                if reusable then
                    handles[value] <- next

                while order.Count > capacity do
                    let old = order.Dequeue()
                    let struct (oldValue, _) = items[old]
                    items.Remove old |> ignore

                    match (if isNull oldValue then (false, 0) else handles.TryGetValue oldValue) with
                    | true, h when h = old -> handles.Remove oldValue |> ignore
                    | _ -> ()

                next)

    member _.TryGet(handle: int) =
        lock gate (fun () ->
            match items.TryGetValue handle with
            | true, entry -> ValueSome entry
            | _ -> ValueNone)

//-------------------------------------------------------------------------------------------------
// Shapes
//-------------------------------------------------------------------------------------------------

let private simpleTypes =
    HashSet<Type>(
        [
            typeof<string>
            typeof<decimal>
            typeof<DateTime>
            typeof<DateTimeOffset>
            typeof<TimeSpan>
            typeof<Guid>
            typeof<bigint>
            typeof<Uri>
            typeof<unit>
            typeof<Version>
            typeof<DateOnly>
            typeof<TimeOnly>
            typeof<Text.Rune>
            typeof<Half>
            typeof<Int128>
            typeof<UInt128>
        ]
    )

let private isSimple (t: Type) =
    t.IsPrimitive
    || t.IsEnum
    || t.IsPointer
    || simpleTypes.Contains t
    || typeof<Type>.IsAssignableFrom t
    || typeof<MemberInfo>.IsAssignableFrom t
    || typeof<Delegate>.IsAssignableFrom t

let private genericDefinition (t: Type) =
    if t.IsGenericType then t.GetGenericTypeDefinition() else null

let private isList (t: Type) = genericDefinition t = typedefof<list<_>>
let private isOption (t: Type) = genericDefinition t = typedefof<option<_>>
let private isMap (t: Type) = genericDefinition t = typedefof<Map<_, _>>
let private isSet (t: Type) = genericDefinition t = typedefof<Set<_>>
let private isLazy (t: Type) = genericDefinition t = typedefof<Lazy<_>>

let private isKeyValuePair (t: Type) =
    genericDefinition t = typedefof<KeyValuePair<_, _>>

/// The union type itself for a value of one of its case subclasses.
let private unionType (t: Type) =
    if FSharpType.IsUnion(t, true) then
        ValueSome t
    else
        match t.BaseType with
        | null -> ValueNone
        | b when b <> typeof<obj> && FSharpType.IsUnion(b, true) -> ValueSome b
        | _ -> ValueNone

/// The T of IEnumerable<T>, if the type has exactly that view of itself.
let elementType (t: Type) =
    let ofInterface (i: Type) =
        if i.IsGenericType && i.GetGenericTypeDefinition() = typedefof<IEnumerable<_>> then
            ValueSome(i.GetGenericArguments()[0])
        else
            ValueNone

    match ofInterface t with
    | ValueSome e -> e
    | ValueNone ->
        t.GetInterfaces()
        |> Array.tryPick (fun i -> match ofInterface i with ValueSome e -> Some e | ValueNone -> None)
        |> Option.defaultValue typeof<obj>

/// The type to describe a value by: its runtime type, except for union case subclasses and
/// closures, which are shown as the union and the function type they implement.
let effectiveType (value: obj) (declared: Type) =
    match value with
    | null -> declared
    | v ->
        let runtime = v.GetType()

        match unionType runtime with
        | ValueSome u when not (isNull declared) && declared.IsAssignableFrom u -> u
        | ValueSome u -> u
        | ValueNone when not (isNull declared) && FSharpType.IsFunction declared -> declared
        | ValueNone when FSharpType.IsFunction runtime ->
            let rec up (t: Type) =
                if isNull t.BaseType || not (FSharpType.IsFunction t.BaseType) then t else up t.BaseType

            up runtime
        | ValueNone -> runtime

[<RequireQualifiedAccess>]
type private Shape =
    | Null
    | Unit
    | String
    | Simple
    | Record
    | AnonymousRecord
    | Union of Type
    | Tuple
    | FSharpList
    | Array
    | Map
    | Set
    | Dictionary
    | Collection
    | Sequence
    | Function
    | Exception
    | Lazy
    | Object

let private shapeOf (value: obj) (t: Type) =
    match value with
    | null when t = typeof<unit> -> Shape.Unit
    | null when not (isNull t) && isOption t -> Shape.Union t
    | null -> Shape.Null
    | _ ->
        match t with
        | t when t = typeof<string> -> Shape.String
        | t when t = typeof<unit> -> Shape.Unit
        | t when isSimple t -> Shape.Simple
        | t when FSharpType.IsFunction t -> Shape.Function
        | t when typeof<exn>.IsAssignableFrom t -> Shape.Exception
        | t when TypeNames.isAnonymousRecord t && FSharpType.IsRecord(t, true) -> Shape.AnonymousRecord
        | t when FSharpType.IsRecord(t, true) -> Shape.Record
        | t when isList t -> Shape.FSharpList
        | t when FSharpType.IsTuple t -> Shape.Tuple
        | t when (unionType t).IsSome -> Shape.Union (unionType t).Value
        | t when t.IsArray -> Shape.Array
        | t when isMap t -> Shape.Map
        | t when isSet t -> Shape.Set
        | t when isLazy t -> Shape.Lazy
        | _ when (value :? IDictionary) -> Shape.Dictionary
        | _ when (value :? ICollection) -> Shape.Collection
        | t when t.GetInterfaces() |> Array.exists (fun i -> genericDefinition i = typedefof<IReadOnlyCollection<_>>) -> Shape.Collection
        | _ when (value :? IEnumerable) -> Shape.Sequence
        | _ -> Shape.Object

let private kindName shape =
    match shape with
    | Shape.Null -> "null"
    | Shape.Unit
    | Shape.Simple -> "primitive"
    | Shape.String -> "string"
    | Shape.Record
    | Shape.AnonymousRecord -> "record"
    | Shape.Union u when isOption u -> "option"
    | Shape.Union _ -> "union"
    | Shape.Tuple -> "tuple"
    | Shape.FSharpList -> "list"
    | Shape.Array -> "array"
    | Shape.Map -> "map"
    | Shape.Set -> "set"
    | Shape.Dictionary -> "map"
    | Shape.Collection
    | Shape.Sequence -> "seq"
    | Shape.Function -> "function"
    | Shape.Exception -> "exception"
    | Shape.Lazy
    | Shape.Object -> "object"

/// The longest F# list that knownCount counts.
let countCap = 100_000

/// The number of items of a collection that knows it without being enumerated.
let private knownCount (value: obj) shape =
    try
        match shape, value with
        | Shape.FSharpList, (:? IEnumerable as items) ->
            // An F# list does not store its length. Stop at a cap so that a huge list does not
            // cost a full walk each time the window describes it: the count is then unknown.
            let e = items.GetEnumerator()
            let mutable n = 0

            while n <= countCap && e.MoveNext() do
                n <- n + 1

            if n > countCap then -1 else n
        | (Shape.Array | Shape.Map | Shape.Set | Shape.Dictionary | Shape.Collection), (:? ICollection as c) -> c.Count
        | (Shape.Map | Shape.Set | Shape.Collection), v ->
            match v.GetType().GetProperty("Count", BindingFlags.Public ||| BindingFlags.Instance) with
            | null -> -1
            | p -> unbox<int> (p.GetValue v)
        | _ -> -1
    with _ ->
        -1

let private readableProperties (t: Type) =
    t.GetProperties(BindingFlags.Public ||| BindingFlags.Instance)
    |> Array.filter (fun p -> p.CanRead && p.GetIndexParameters().Length = 0 && not (isNull p.GetMethod))
    |> Array.sortBy (fun p -> p.MetadataToken)

let private publicFields (t: Type) =
    t.GetFields(BindingFlags.Public ||| BindingFlags.Instance)
    |> Array.sortBy (fun f -> f.MetadataToken)

/// Items can be shown as rows of a table: records, tuples, key-value pairs and objects with properties.
let private tabularElement (e: Type) =
    not (isNull e)
    && e <> typeof<obj>
    && not (isSimple e)
    && e <> typeof<string>
    && not (FSharpType.IsFunction e)
    && (FSharpType.IsRecord(e, true)
        || FSharpType.IsTuple e
        || isKeyValuePair e
        || ((unionType e).IsNone && readableProperties(e).Length > 0))

//-------------------------------------------------------------------------------------------------
// Previews
//-------------------------------------------------------------------------------------------------

let private invariant = CultureInfo.InvariantCulture

let private escapeString (s: string) (limit: int) =
    let sb = StringBuilder("\"")
    let shown = if s.Length > limit then s.Substring(0, limit) else s

    for c in shown do
        match c with
        | '"' -> sb.Append "\\\"" |> ignore
        | '\\' -> sb.Append "\\\\" |> ignore
        | '\n' -> sb.Append "\\n" |> ignore
        | '\r' -> sb.Append "\\r" |> ignore
        | '\t' -> sb.Append "\\t" |> ignore
        | c when Char.IsControl c -> sb.Append($"\\u{int c:x4}") |> ignore
        | c -> sb.Append c |> ignore

    if s.Length > limit then sb.Append "…" |> ignore
    sb.Append('"').ToString()

let private floatText (x: float) =
    if Double.IsNaN x then "nan"
    elif Double.IsPositiveInfinity x then "infinity"
    elif Double.IsNegativeInfinity x then "-infinity"
    else
        let s = x.ToString("R", invariant)
        if s.IndexOfAny [| '.'; 'E'; 'e' |] >= 0 then s else s + ".0"

let private simpleText (value: obj) =
    match value with
    | :? int as x -> x.ToString invariant
    | :? float as x -> floatText x
    | :? bool as x -> if x then "true" else "false"
    | :? char as c -> if c = '\'' then "'\\''" elif Char.IsControl c then $"'\\u{int c:x4}'" else $"'{c}'"
    | :? int64 as x -> x.ToString invariant + "L"
    | :? float32 as x -> (floatText (float x)).Replace(".0", ".0") + "f"
    | :? decimal as x -> x.ToString invariant + "M"
    | :? byte as x -> x.ToString invariant + "uy"
    | :? sbyte as x -> x.ToString invariant + "y"
    | :? int16 as x -> x.ToString invariant + "s"
    | :? uint16 as x -> x.ToString invariant + "us"
    | :? uint32 as x -> x.ToString invariant + "u"
    | :? uint64 as x -> x.ToString invariant + "UL"
    | :? bigint as x -> x.ToString() + "I"
    | :? nativeint as x -> string x + "n"
    | :? unativeint as x -> string x + "un"
    | :? Enum as e -> $"{TypeNames.format (e.GetType())}.{e}"
    | :? Type as t -> $"typeof<{TypeNames.format t}>"
    | v -> string v

let private overridesToString (t: Type) =
    match t.GetMethod("ToString", BindingFlags.Public ||| BindingFlags.Instance, null, Type.EmptyTypes, null) with
    | null -> false
    | m -> m.DeclaringType <> typeof<obj> && m.DeclaringType <> typeof<ValueType>

let private singleLine (s: string) =
    if isNull s then "null"
    else
        let collapsed = Text.RegularExpressions.Regex.Replace(s.Trim(), @"\s*\r?\n\s*", " ")
        if collapsed.Length > 160 then collapsed.Substring(0, 160) + "…" else collapsed

let private safeGet (f: unit -> obj) =
    try
        Ok(f ())
    with e ->
        let e = match e with :? TargetInvocationException as t when not (isNull t.InnerException) -> t.InnerException | e -> e
        Error $"<{e.GetType().Name}: {e.Message}>"

/// Up to `limit` items, and whether there were more. Only for collections, whose enumeration has no
/// side effects; a lazy seq is not enumerated for a preview.
let private firstItems (items: IEnumerable) (limit: int) =
    let result = ResizeArray<obj>()
    let e = items.GetEnumerator()

    try
        while result.Count <= limit && e.MoveNext() do
            result.Add e.Current
    finally
        match e with
        | :? IDisposable as d -> d.Dispose()
        | _ -> ()

    let more = result.Count > limit
    if more then result.RemoveAt(result.Count - 1)
    result, more

/// A one-line preview, F# syntax where there is one. `budget` bounds the length.
let rec private write (sb: StringBuilder) (depth: int) (value: obj) (declared: Type) =
    let t = effectiveType value declared
    let full () = sb.Length > 240

    let items (opening: string) (closing: string) (collection: IEnumerable) (each: obj -> unit) =
        sb.Append opening |> ignore

        if depth > 2 then
            sb.Append "…" |> ignore
        else
            let shown, more = firstItems collection 8

            shown
            |> Seq.iteri (fun i item ->
                if not (full ()) then
                    if i > 0 then sb.Append "; " |> ignore
                    each item)

            if more || full () then sb.Append(if shown.Count > 0 then "; …" else "…") |> ignore

        sb.Append closing |> ignore

    let element = elementType t

    match shapeOf value t with
    | _ when full () -> sb.Append "…" |> ignore
    | Shape.Null -> sb.Append "null" |> ignore
    | Shape.Unit -> sb.Append "()" |> ignore
    | Shape.String -> sb.Append(escapeString (value :?> string) 120) |> ignore
    | Shape.Simple -> sb.Append(simpleText value) |> ignore
    | Shape.Function -> sb.Append "<fun>" |> ignore
    | Shape.Exception ->
        let e = value :?> exn
        sb.Append($"{TypeNames.format (e.GetType())}: {singleLine e.Message}") |> ignore
    | Shape.Record
    | Shape.AnonymousRecord as shape ->
        let opening, closing = if shape = Shape.Record then "{ ", " }" else "{| ", " |}"

        if depth > 2 then
            sb.Append(opening.Trim() + " … " + closing.Trim()) |> ignore
        else
            sb.Append opening |> ignore

            Array.zip (FSharpType.GetRecordFields(t, true)) (FSharpValue.GetRecordFields(value, true))
            |> Array.iteri (fun i (field, v) ->
                if not (full ()) then
                    if i > 0 then sb.Append "; " |> ignore
                    sb.Append(field.Name).Append(" = ") |> ignore
                    write sb (depth + 1) v field.PropertyType)

            sb.Append closing |> ignore
    | Shape.Union u ->
        match value with
        | null -> sb.Append "None" |> ignore
        | _ ->
            let case, fields = FSharpValue.GetUnionFields(value, u, true)
            sb.Append case.Name |> ignore
            let types = case.GetFields()

            match fields with
            | [||] -> ()
            // A recursive union (`S (S (S Z))`) can nest deeper than the stack allows.
            | _ when depth > 2 -> sb.Append " …" |> ignore
            | [| single |] ->
                // `Some (Circle 1.0)`, `Some (1, 2)`, but `Some 1` and `Some [1; 2]`.
                // Write the field into sb itself, so that the length budget counts it, then
                // take it out again to see whether it needs parentheses.
                let start = sb.Length
                write sb (depth + 1) single types[0].PropertyType
                let text = sb.ToString(start, sb.Length - start)
                sb.Length <- start

                let bracketed = text.Length > 0 && "[{(\"'<".IndexOf text[0] >= 0
                let needsParens = not bracketed && text.Contains " "
                sb.Append(' ') |> ignore
                if needsParens then sb.Append('(').Append(text).Append(')') |> ignore else sb.Append text |> ignore
            | many ->
                sb.Append " (" |> ignore

                many
                |> Array.iteri (fun i v ->
                    if i > 0 then sb.Append ", " |> ignore
                    write sb (depth + 1) v types[i].PropertyType)

                sb.Append ')' |> ignore
    | Shape.Tuple ->
        if t.IsValueType then sb.Append "struct " |> ignore
        sb.Append '(' |> ignore
        let types = FSharpType.GetTupleElements t

        FSharpValue.GetTupleFields value
        |> Array.iteri (fun i v ->
            if i > 0 then sb.Append ", " |> ignore
            write sb (depth + 1) v types[i])

        sb.Append ')' |> ignore
    | Shape.FSharpList -> items "[" "]" (value :?> IEnumerable) (fun item -> write sb (depth + 1) item element)
    | Shape.Array -> items "[|" "|]" (value :?> IEnumerable) (fun item -> write sb (depth + 1) item (t.GetElementType()))
    | Shape.Set -> items "set [" "]" (value :?> IEnumerable) (fun item -> write sb (depth + 1) item element)
    | Shape.Map
    | Shape.Dictionary as shape ->
        let opening = if shape = Shape.Map then "map [" else "dict ["

        items opening "]" (value :?> IEnumerable) (fun item ->
            match item with
            | :? DictionaryEntry as entry ->
                sb.Append '(' |> ignore
                write sb (depth + 1) entry.Key typeof<obj>
                sb.Append ", " |> ignore
                write sb (depth + 1) entry.Value typeof<obj>
                sb.Append ')' |> ignore
            | pair when not (isNull pair) && isKeyValuePair (pair.GetType()) ->
                let pt = pair.GetType()
                sb.Append '(' |> ignore
                write sb (depth + 1) (pt.GetProperty("Key").GetValue pair) (pt.GetGenericArguments()[0])
                sb.Append ", " |> ignore
                write sb (depth + 1) (pt.GetProperty("Value").GetValue pair) (pt.GetGenericArguments()[1])
                sb.Append ')' |> ignore
            | other -> write sb (depth + 1) other typeof<obj>)
    | Shape.Collection -> items "seq [" "]" (value :?> IEnumerable) (fun item -> write sb (depth + 1) item element)
    | Shape.Sequence -> sb.Append "seq [ … ]" |> ignore
    | Shape.Lazy ->
        let created = t.GetProperty("IsValueCreated").GetValue value :?> bool

        if created then
            sb.Append "lazy (" |> ignore
            write sb (depth + 1) (t.GetProperty("Value").GetValue value) (t.GetGenericArguments()[0])
            sb.Append ')' |> ignore
        else
            sb.Append "<unevaluated>" |> ignore
    | Shape.Object ->
        if overridesToString t then
            match safeGet (fun () -> box (value.ToString())) with
            | Ok text -> sb.Append(singleLine (text :?> string)) |> ignore
            | Error message -> sb.Append message |> ignore
        else
            let props = readableProperties t
            sb.Append(TypeNames.format t) |> ignore

            if props.Length > 0 && depth <= 1 then
                sb.Append " { " |> ignore

                props
                |> Array.truncate 6
                |> Array.iteri (fun i p ->
                    if not (full ()) then
                        if i > 0 then sb.Append "; " |> ignore
                        sb.Append(p.Name).Append(" = ") |> ignore

                        match safeGet (fun () -> p.GetValue value) with
                        | Ok v -> write sb (depth + 1) v p.PropertyType
                        | Error message -> sb.Append message |> ignore)

                if props.Length > 6 then sb.Append "; …" |> ignore
                sb.Append " }" |> ignore

let preview (value: obj) (declared: Type) =
    let sb = StringBuilder()

    try
        write sb 0 value declared
    with e ->
        sb.Append($" <{e.GetType().Name}: {e.Message}>") |> ignore

    let text = sb.ToString()
    if text.Length > 300 then text.Substring(0, 300) + "…" else text

//-------------------------------------------------------------------------------------------------
// Code
//-------------------------------------------------------------------------------------------------

exception private NotCode

/// The longest code (in characters of its values) that `code` makes. A longer value is not worth a
/// paste, and a limit keeps the cost low: `describe` makes the code of each row.
let codeBudget = 20_000

let private codeOfSimple (value: obj) =
    let text (s: string) = escapeString s Int32.MaxValue
    let ticks (x: int64) = x.ToString invariant + "L"

    // A time in whole seconds gets the parts that a person reads. A time with fractions of a second
    // gets its ticks, so that the code makes the same value.
    let whole (t: int64) = t % TimeSpan.TicksPerSecond = 0L

    match value with
    | :? DateTime as d when whole d.Ticks && d.Kind = DateTimeKind.Unspecified && d.TimeOfDay = TimeSpan.Zero ->
        $"System.DateTime({d.Year}, {d.Month}, {d.Day})"
    | :? DateTime as d when whole d.Ticks ->
        let kind = if d.Kind = DateTimeKind.Unspecified then "" else $", System.DateTimeKind.{d.Kind}"
        $"System.DateTime({d.Year}, {d.Month}, {d.Day}, {d.Hour}, {d.Minute}, {d.Second}{kind})"
    | :? DateTime as d -> $"System.DateTime({ticks d.Ticks}, System.DateTimeKind.{d.Kind})"
    | :? DateTimeOffset as d when whole d.Ticks && whole d.Offset.Ticks ->
        let o = d.Offset
        $"System.DateTimeOffset({d.Year}, {d.Month}, {d.Day}, {d.Hour}, {d.Minute}, {d.Second}, System.TimeSpan({o.Hours}, {o.Minutes}, {o.Seconds}))"
    | :? DateTimeOffset as d -> $"System.DateTimeOffset({ticks d.Ticks}, System.TimeSpan({ticks d.Offset.Ticks}))"
    | :? TimeSpan as span when whole span.Ticks ->
        $"System.TimeSpan({span.Days}, {span.Hours}, {span.Minutes}, {span.Seconds})"
    | :? TimeSpan as span -> $"System.TimeSpan({ticks span.Ticks})"
    | :? DateOnly as d -> $"System.DateOnly({d.Year}, {d.Month}, {d.Day})"
    | :? TimeOnly as time when whole time.Ticks -> $"System.TimeOnly({time.Hour}, {time.Minute}, {time.Second})"
    | :? TimeOnly as time -> $"System.TimeOnly({ticks time.Ticks})"
    | :? Guid as g -> $"System.Guid(\"{g}\")"
    | :? Uri as u -> $"System.Uri({text u.OriginalString})"
    | :? Version as v -> $"System.Version({text (string v)})"
    | :? Enum as e ->
        let t = e.GetType()
        let name = TypeNames.format t

        if Enum.IsDefined(t, e) then
            $"{name}.{e}"
        else
            // A combination of flags is "A, B". A value with no name is a number: no code.
            let parts = (string e).Split([| ", " |], StringSplitOptions.None)

            if t.IsDefined(typeof<FlagsAttribute>, false) && parts |> Array.forall (fun p -> p.Length > 0 && (Char.IsLetter p[0] || p[0] = '_')) then
                parts |> Array.map (fun p -> $"{name}.{p}") |> String.concat " ||| "
            else
                raise NotCode
    | :? Type as t when not t.ContainsGenericParameters -> $"typeof<{TypeNames.format t}>"
    | :? MemberInfo
    | :? Delegate
    | :? Text.Rune
    | :? Half
    | :? Int128
    | :? UInt128 -> raise NotCode
    | v -> simpleText v

/// The generic parameters that a type uses.
let rec private typeParameters (t: Type) : Type seq =
    if t.IsGenericParameter then Seq.singleton t
    elif t.HasElementType then typeParameters (t.GetElementType())
    elif t.IsGenericType then t.GetGenericArguments() |> Seq.collect typeParameters
    else Seq.empty

/// The case of a generic union does not fix all the type arguments: `None`, and `Ok 1` (the
/// error type).
let private openCase (u: Type) (tag: int) =
    u.IsGenericType
    && (let definition = u.GetGenericTypeDefinition()
        let case = (FSharpType.GetUnionCases(definition, true))[tag]
        let used = HashSet<Type>(case.GetFields() |> Seq.collect (fun f -> typeParameters f.PropertyType))
        definition.GetGenericArguments() |> Array.exists (fun p -> not (used.Contains p)))

/// The value as F# code that makes it again, for "Copy as F#", and whether the code needs its
/// type in a `let` (see codeNeedsType). Null when there is no code: a function,
/// an object, an exception, a lazy seq, or code longer than codeBudget. When the code of a
/// collection or a record is longer than 80 characters, it goes on more than one line: short items
/// share lines of up to 80 characters, and other items and the fields of a record get a line each.
let codeAndType (value: obj) (declared: Type) : string * bool =
    let mutable spent = 0
    let mutable needsType = false

    // Only the values count: punctuation is at most a few times more.
    let spend (s: string) =
        spent <- spent + s.Length
        if spent > codeBudget then raise NotCode
        s

    let rec write (depth: int) (value: obj) (declared: Type) : string =
        if depth > 100 then raise NotCode
        let t = effectiveType value declared
        let element = elementType t
        let inner (v: obj) (vt: Type) = write (depth + 1) v vt

        // An argument of a union case or of `lazy`: `Some (Circle 1.0)`, but `Some 1` and `Some [1]`.
        let argument (code: string) =
            let bracketed = code.Length > 0 && "[{(\"'".IndexOf code[0] >= 0
            if not bracketed && (code.Contains " " || code.StartsWith "-") then $"({code})" else code

        let layout (pack: bool) (opening: string) (closing: string) (parts: string list) =
            let line = opening + String.Join("; ", parts) + closing

            if depth > 0 || line.Length <= 80 || parts.Length < 2 then
                line
            else
                let opening = opening.TrimEnd() + " "
                let indent = String(' ', opening.Length)

                let lines =
                    if pack && parts |> List.forall (fun p -> p.Length <= 20) then
                        // Items on a line until it is full: "[ 1; 2; 3" and then "  4; 5 ]".
                        let lines = ResizeArray<string>()
                        let current = Text.StringBuilder()

                        for part in parts do
                            if current.Length > 0 && indent.Length + current.Length + 2 + part.Length > 78 then
                                lines.Add(current.ToString())
                                current.Clear() |> ignore

                            if current.Length > 0 then current.Append "; " |> ignore
                            current.Append part |> ignore

                        lines.Add(current.ToString())
                        List.ofSeq lines
                    else
                        parts

                opening + String.Join("\n" + indent, lines) + " " + closing.TrimStart()

        let block opening closing parts = layout true opening closing parts

        let items (collection: IEnumerable) (each: obj -> string) =
            let parts = [ for item in collection -> each item ]
            // `[]` has no type of its own.
            if parts.IsEmpty then needsType <- true
            parts

        let pair (item: obj) =
            match item with
            | :? DictionaryEntry as entry -> $"({inner entry.Key typeof<obj>}, {inner entry.Value typeof<obj>})"
            | null -> raise NotCode
            | kv ->
                let pt = kv.GetType()
                let arguments = pt.GetGenericArguments()
                let key = inner (pt.GetProperty("Key").GetValue kv) arguments[0]
                let v = inner (pt.GetProperty("Value").GetValue kv) arguments[1]
                $"({key}, {v})"

        match shapeOf value t with
        | Shape.Null ->
            needsType <- true
            spend "null"
        | Shape.Unit -> spend "()"
        | Shape.String -> spend (escapeString (value :?> string) Int32.MaxValue)
        | Shape.Simple -> spend (codeOfSimple value)
        | Shape.Record
        | Shape.AnonymousRecord as shape ->
            let opening, closing = if shape = Shape.Record then "{ ", " }" else "{| ", " |}"

            Array.zip (FSharpType.GetRecordFields(t, true)) (FSharpValue.GetRecordFields(value, true))
            |> Array.map (fun (field, v) -> $"{field.Name} = {inner v field.PropertyType}")
            |> List.ofArray
            |> layout false opening closing
        | Shape.Union u ->
            match value with
            | null ->
                needsType <- true
                spend "None"
            | _ ->
                let case, fields = FSharpValue.GetUnionFields(value, u, true)
                if openCase u case.Tag then needsType <- true
                let qualified = u.IsDefined(typeof<RequireQualifiedAccessAttribute>, true)
                let name = spend (if qualified then $"{u.Name.Split('`')[0]}.{case.Name}" else case.Name)
                let types = case.GetFields()

                match fields with
                | [||] -> name
                | [| single |] -> name + " " + argument (inner single types[0].PropertyType)
                | many -> name + " (" + String.Join(", ", many |> Array.mapi (fun i v -> inner v types[i].PropertyType)) + ")"
        | Shape.Tuple ->
            let types = FSharpType.GetTupleElements t
            let parts = FSharpValue.GetTupleFields value |> Array.mapi (fun i v -> inner v types[i])
            (if t.IsValueType then "struct (" else "(") + String.Join(", ", parts) + ")"
        | Shape.FSharpList -> items (value :?> IEnumerable) (fun item -> inner item element) |> block "[" "]"
        | Shape.Array when t.GetArrayRank() = 1 ->
            items (value :?> IEnumerable) (fun item -> inner item (t.GetElementType())) |> block "[|" "|]"
        | Shape.Set -> items (value :?> IEnumerable) (fun item -> inner item element) |> block "set [" "]"
        | Shape.Map -> items (value :?> IEnumerable) pair |> block "Map [" "]"
        | Shape.Dictionary when genericDefinition t = typedefof<Dictionary<_, _>> ->
            "System.Collections.Generic.Dictionary(" + (items (value :?> IEnumerable) pair |> block "dict [" "]") + ")"
        // The dictionary that `dict` makes: an F# type that is not public.
        | Shape.Dictionary when t.Assembly = typeof<list<int>>.Assembly ->
            items (value :?> IEnumerable) pair |> block "dict [" "]"
        | Shape.Collection when genericDefinition t = typedefof<List<_>> ->
            items (value :?> IEnumerable) (fun item -> inner item element) |> block "ResizeArray [" "]"
        | Shape.Collection when genericDefinition t = typedefof<HashSet<_>> ->
            items (value :?> IEnumerable) (fun item -> inner item element)
            |> block "System.Collections.Generic.HashSet [" "]"
        | Shape.Lazy when (t.GetProperty("IsValueCreated").GetValue value :?> bool) ->
            "lazy " + argument (inner (t.GetProperty("Value").GetValue value) (t.GetGenericArguments()[0]))
        | _ -> raise NotCode

    try
        let text = write 0 value declared
        text, needsType
    with _ ->
        null, false

/// The value as F# code that makes it again. Null when there is none (see codeAndType).
let code (value: obj) (declared: Type) = fst (codeAndType value declared)

//-------------------------------------------------------------------------------------------------
// Rows
//-------------------------------------------------------------------------------------------------

let private pageSize = 100

let private numericTypes =
    HashSet<Type>(
        [ typeof<int>; typeof<int64>; typeof<int16>; typeof<sbyte>; typeof<byte>; typeof<uint16>; typeof<uint32>
          typeof<uint64>; typeof<float>; typeof<float32>; typeof<decimal>; typeof<bigint> ]
    )

/// Items that a chart can show: numbers, (x, y) pairs of numbers, and map entries from numbers to numbers.
let private chartElement (e: Type) =
    let pair (types: Type[]) = types.Length = 2 && numericTypes.Contains types[0] && numericTypes.Contains types[1]
    numericTypes.Contains e
    || (FSharpType.IsTuple e && pair (FSharpType.GetTupleElements e))
    || (isKeyValuePair e && pair (e.GetGenericArguments()))

/// The file format of image bytes, from their first bytes: PNG, JPEG, GIF or BMP.
let private imageSignature (bytes: byte[]) =
    let starts (prefix: byte[]) = bytes.Length > prefix.Length && Array.forall2 (=) prefix bytes[.. prefix.Length - 1]

    starts [| 0x89uy; 0x50uy; 0x4Euy; 0x47uy; 0x0Duy; 0x0Auy; 0x1Auy; 0x0Auy |]
    || starts [| 0xFFuy; 0xD8uy; 0xFFuy |]
    || starts "GIF8"B
    || (starts "BM"B && bytes.Length > 26)

/// A picture: a System.Drawing.Image (WinForms, ScottPlot, ...) or the bytes of an image file.
let isImage (value: obj) =
    match value with
    | :? System.Drawing.Image -> true
    | :? (byte[]) as bytes -> imageSignature bytes
    | _ -> false

/// The picture of an image value, as a file's bytes.
let image (value: obj) : ImageResult =
    match value with
    | :? System.Drawing.Image as picture ->
        use stream = new IO.MemoryStream()
        picture.Save(stream, System.Drawing.Imaging.ImageFormat.Png)
        { data = stream.ToArray(); width = picture.Width; height = picture.Height }
    | :? (byte[]) as bytes when imageSignature bytes ->
        // The size comes from the decoder in the window; the bytes are enough.
        { data = bytes; width = 0; height = 0 }
    | _ -> Unchecked.defaultof<_>

/// The description of one value, registered under a handle when it has rows to show.
let rec describe (registry: Registry) (name: string) (value: obj) (declared: Type) (typeName: string) : ValueInfo =
    let t = effectiveType value declared
    let shape = shapeOf value t

    let expandable =
        match shape with
        | Shape.Null
        | Shape.Unit
        | Shape.String
        | Shape.Simple
        | Shape.Function -> false
        | Shape.Union u ->
            not (isNull value)
            && (FSharpValue.GetUnionFields(value, u, true) |> snd).Length > 0
        | Shape.Object -> readableProperties(t).Length > 0 || publicFields(t).Length > 0
        | _ -> true

    let isCollection =
        match shape with
        | Shape.FSharpList
        | Shape.Array
        | Shape.Map
        | Shape.Set
        | Shape.Dictionary
        | Shape.Collection
        | Shape.Sequence -> true
        | _ -> false

    let codeText, codeNeedsType = codeAndType value declared

    {
        name = name
        typeName = (if String.IsNullOrEmpty typeName then TypeNames.format t else typeName)
        text = preview value t
        handle = (if expandable || isImage value then registry.Add(value, t) else 0)
        kind = kindName shape
        count = (if isCollection then knownCount value shape else -1)
        // A byte array shows as a hex table (offset, bytes, text).
        tabular = isCollection && (t = typeof<byte[]> || tabularElement (if t.IsArray then t.GetElementType() else elementType t))
        chartable = isCollection && chartElement (if t.IsArray then t.GetElementType() else elementType t)
        image = isImage value
        code = codeText
        codeNeedsType = codeNeedsType
    }

let private row registry name value declared = describe registry name value declared null

/// Rows for items `start`..: a page of them, then a row for the rest.
let private itemRows (registry: Registry) (items: IEnumerable) (start: int) (element: Type) (label: int -> obj -> string * obj * Type) =
    let rows = ResizeArray<ValueInfo>()
    let e = items.GetEnumerator()

    try
        let mutable index = 0
        let mutable go = true

        while go && e.MoveNext() do
            if index >= start + pageSize then
                rows.Add
                    {
                        name = "…"
                        typeName = ""
                        text = "More items"
                        handle = registry.Add(box { Items = items; Start = index; ElementType = element }, typeof<Remaining>)
                        kind = "more"
                        count = -1
                        tabular = false; chartable = false; image = false; code = null; codeNeedsType = false
                    }

                go <- false
            elif index >= start then
                let name, v, t = label index e.Current
                rows.Add(row registry name v t)

            index <- index + 1
    finally
        match e with
        | :? IDisposable as d -> d.Dispose()
        | _ -> ()

    rows.ToArray()

let private pairLabel (index: int) (item: obj) =
    match item with
    | :? DictionaryEntry as entry -> $"[{preview entry.Key typeof<obj>}]", entry.Value, typeof<obj>
    | pair when not (isNull pair) && isKeyValuePair (pair.GetType()) ->
        let pt = pair.GetType()
        let key = pt.GetProperty("Key").GetValue pair
        $"[{preview key (pt.GetGenericArguments()[0])}]", pt.GetProperty("Value").GetValue pair, pt.GetGenericArguments()[1]
    | other -> $"[{index}]", other, typeof<obj>

let private memberRows (registry: Registry) (value: obj) (t: Type) =
    let properties =
        readableProperties t
        |> Array.map (fun p ->
            match safeGet (fun () -> p.GetValue value) with
            | Ok v -> row registry p.Name v p.PropertyType
            | Error message ->
                {
                    name = p.Name
                    typeName = TypeNames.format p.PropertyType
                    text = message
                    handle = 0
                    kind = "exception"
                    count = -1
                    tabular = false; chartable = false; image = false; code = null; codeNeedsType = false
                })

    let fields =
        publicFields t
        |> Array.map (fun f ->
            match safeGet (fun () -> f.GetValue value) with
            | Ok v -> row registry f.Name v f.FieldType
            | Error message -> { name = f.Name; typeName = TypeNames.format f.FieldType; text = message; handle = 0; kind = "exception"; count = -1; tabular = false; chartable = false; image = false; code = null; codeNeedsType = false })

    Array.append properties fields

/// The rows under a value.
let children (registry: Registry) (value: obj) (t: Type) : ValueInfo[] =
    match value with
    | :? Remaining as rest ->
        let label = if isKeyValuePair rest.ElementType then pairLabel else (fun i item -> $"[{i}]", item, rest.ElementType)
        itemRows registry rest.Items rest.Start rest.ElementType label
    | _ ->
        let t = effectiveType value t

        match shapeOf value t with
        | Shape.Record
        | Shape.AnonymousRecord ->
            Array.zip (FSharpType.GetRecordFields(t, true)) (FSharpValue.GetRecordFields(value, true))
            |> Array.map (fun (field, v) -> row registry field.Name v field.PropertyType)
        | Shape.Union u when not (isNull value) ->
            let case, fields = FSharpValue.GetUnionFields(value, u, true)
            Array.zip (case.GetFields()) fields |> Array.map (fun (field, v) -> row registry field.Name v field.PropertyType)
        | Shape.Tuple ->
            Array.zip (FSharpType.GetTupleElements t) (FSharpValue.GetTupleFields value)
            |> Array.mapi (fun i (et, v) -> row registry $"Item{i + 1}" v et)
        | Shape.FSharpList
        | Shape.Set
        | Shape.Collection
        | Shape.Sequence ->
            let element = elementType t
            let label = if isKeyValuePair element then pairLabel else (fun i item -> $"[{i}]", item, element)
            itemRows registry (value :?> IEnumerable) 0 element label
        | Shape.Array ->
            let array = value :?> Array

            if array.Rank = 1 then
                itemRows registry array 0 (t.GetElementType()) (fun i item -> $"[{i}]", item, t.GetElementType())
            else
                // Multidimensional: rows in storage order, labelled with their indices.
                let lengths = Array.init array.Rank array.GetLength

                let indexOf (n: int) =
                    let idx = Array.zeroCreate array.Rank
                    let mutable rest = n

                    for d in array.Rank - 1 .. -1 .. 0 do
                        idx[d] <- rest % lengths[d]
                        rest <- rest / lengths[d]

                    idx

                itemRows registry array 0 (t.GetElementType()) (fun i item ->
                    let idx = indexOf i |> Array.map string |> String.concat ", "
                    $"[{idx}]", item, t.GetElementType())
        | Shape.Map
        | Shape.Dictionary -> itemRows registry (value :?> IEnumerable) 0 (elementType t) pairLabel
        | Shape.Exception ->
            let e = value :?> exn
            let first = [| row registry "Message" (box e.Message) typeof<string> |]

            let rest =
                memberRows registry value t
                |> Array.filter (fun r -> r.name <> "Message" && r.name <> "TargetSite" && not (r.name = "Data" && e.Data.Count = 0))

            Array.append first rest
        | Shape.Lazy ->
            let created = t.GetProperty("IsValueCreated").GetValue value :?> bool

            [|
                row registry "IsValueCreated" (box created) typeof<bool>
                if created then
                    row registry "Value" (t.GetProperty("Value").GetValue value) (t.GetGenericArguments()[0])
            |]
        | Shape.Object -> memberRows registry value t
        | _ -> [||]

//-------------------------------------------------------------------------------------------------
// Tables
//-------------------------------------------------------------------------------------------------

let private cellText (value: obj) (t: Type) =
    match value with
    | :? string as s -> if s.Length > 200 then s.Substring(0, 200) + "…" else s.Replace("\r", "").Replace('\n', ' ')
    | _ -> preview value t

/// The first `maxRows` items as rows of cells, with columns from the item type.
/// A hex dump: 16 bytes in a row, with their offset and their ASCII text.
let private hexTable (bytes: byte[]) (maxRows: int) : TableResult =
    let rowCount = (bytes.Length + 15) / 16

    let rows =
        [| for r in 0 .. min rowCount maxRows - 1 do
               let start = r * 16
               let chunk = bytes[start .. min (start + 15) (bytes.Length - 1)]
               let hex = chunk |> Array.map (fun b -> b.ToString "X2") |> String.concat " "
               let text = chunk |> Array.map (fun b -> if b >= 32uy && b < 127uy then char b else '.') |> String
               [| start.ToString "X8"; hex; text |] |]

    { columns = [| "Offset"; "Bytes"; "Text" |]; rows = rows; total = rowCount }

let table (value: obj) (t: Type) (maxRows: int) : TableResult =
  match value with
  | :? (byte[]) as bytes -> hexTable bytes maxRows
  | _ ->
    let t = effectiveType value t
    let element = if t.IsArray then t.GetElementType() else elementType t
    let items, more = firstItems (value :?> IEnumerable) maxRows

    let sample =
        if tabularElement element then element
        else
            match items |> Seq.tryFind (isNull >> not) with
            | Some first -> effectiveType first element
            | None -> element

    let columns, cells =
        match sample with
        | e when FSharpType.IsRecord(e, true) ->
            let fields = FSharpType.GetRecordFields(e, true)
            fields |> Array.map _.Name, (fun (item: obj) -> Array.map2 (fun (f: PropertyInfo) v -> cellText v f.PropertyType) fields (FSharpValue.GetRecordFields(item, true)))
        | e when FSharpType.IsTuple e ->
            let types = FSharpType.GetTupleElements e
            types |> Array.mapi (fun i _ -> $"Item{i + 1}"), (fun item -> Array.map2 (fun v et -> cellText v et) (FSharpValue.GetTupleFields item) types)
        | e when isKeyValuePair e ->
            let args = e.GetGenericArguments()
            [| "Key"; "Value" |], (fun item -> [| cellText (e.GetProperty("Key").GetValue item) args[0]; cellText (e.GetProperty("Value").GetValue item) args[1] |])
        | e when not (isSimple e) && e <> typeof<string> && (unionType e).IsNone && readableProperties(e).Length > 0 ->
            let props = readableProperties e |> Array.truncate 40
            props |> Array.map _.Name, (fun item ->
                props |> Array.map (fun p ->
                    match safeGet (fun () -> p.GetValue item) with
                    | Ok v -> cellText v p.PropertyType
                    | Error message -> message))
        | e -> [| "Value" |], (fun item -> [| cellText item e |])

    let rows =
        items
        |> Seq.map (fun item ->
            match item with
            | null -> Array.create columns.Length "null"
            | item ->
                try
                    cells item
                with e ->
                    Array.append [| $"<{e.GetType().Name}: {e.Message}>" |] (Array.create (columns.Length - 1) ""))
        |> Seq.toArray

    let total =
        if not more then rows.Length
        else
            match value with
            | :? ICollection as c -> c.Count
            | _ -> -1

    { columns = columns; rows = rows; total = total }

//-------------------------------------------------------------------------------------------------
// Charts
//-------------------------------------------------------------------------------------------------

let private toFloat (value: obj) =
    match value with
    | null -> nan
    | :? bigint as b -> float b
    | v -> Convert.ToDouble(v, CultureInfo.InvariantCulture)

/// The first `maxPoints` items as numbers: y values, and x values for pairs and map entries.
let chart (value: obj) (t: Type) (maxPoints: int) : ChartResult =
    let t = effectiveType value t
    let element = if t.IsArray then t.GetElementType() else elementType t
    let items, _ = firstItems (value :?> IEnumerable) maxPoints

    let point: obj -> float * float =
        if FSharpType.IsTuple element then
            fun item ->
                let fields = FSharpValue.GetTupleFields item
                toFloat fields[0], toFloat fields[1]
        elif isKeyValuePair element then
            let key = element.GetProperty "Key"
            let v = element.GetProperty "Value"
            fun item -> toFloat (key.GetValue item), toFloat (v.GetValue item)
        else
            fun item -> nan, toFloat item

    let points = items |> Seq.map point |> Array.ofSeq
    let indexed = numericTypes.Contains element

    {
        ys = points |> Array.map snd
        xs = (if indexed then null else points |> Array.map fst)
        total = knownCount value (shapeOf value t)
    }

