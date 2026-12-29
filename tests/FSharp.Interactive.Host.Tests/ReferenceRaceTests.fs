/// Checks of the input run on other threads than the code. `#r` changes the references of the
/// session, so these tests check the input without a pause while `#r` runs.
module FSharp.Interactive.Host.Tests.ReferenceRaceTests

open System
open System.Collections.Concurrent
open System.IO
open System.Reflection
open System.Reflection.Emit
open System.Threading
open Xunit

open FSharp.Interactive.Protocol
open FSharp.Interactive.Host.Tests.Harness

let private define (name: string) =
    let assembly = PersistedAssemblyBuilder(AssemblyName(name, Version = Version(1, 0, 0, 0)), typeof<obj>.Assembly)
    assembly, assembly.DefineDynamicModule(name).DefineType($"{name}.T", TypeAttributes.Public ||| TypeAttributes.Class)

/// Writes `RaceDep<i>.dll` with an empty class, and `RaceLib<i>.dll`. The class in RaceLib has
/// `Get`, which returns i, and `Dep`, which returns the class of RaceDep. The compiler loads RaceDep
/// when it first needs that class.
let private writeLibrary (folder: string) (i: int) =
    let dependency, dep = define $"RaceDep{i}"
    let constructor = dep.DefineDefaultConstructor MethodAttributes.Public
    dep.CreateType() |> ignore
    dependency.Save(Path.Combine(folder, $"RaceDep{i}.dll"))

    let library, t = define $"RaceLib{i}"

    let method (name: string) (returns: Type) (emit: ILGenerator -> unit) =
        let il = t.DefineMethod(name, MethodAttributes.Public ||| MethodAttributes.Static, returns, Type.EmptyTypes).GetILGenerator()
        emit il
        il.Emit OpCodes.Ret

    method "Get" typeof<int> (fun il -> il.Emit(OpCodes.Ldc_I4, i))
    method "Dep" dep (fun il -> il.Emit(OpCodes.Newobj, constructor))
    t.CreateType() |> ignore
    let path = Path.Combine(folder, $"RaceLib{i}.dll")
    library.Save path
    path.Replace("\\", "/")

let private failure (r: ExecuteResult) =
    let messages = r.diagnostics |> Array.map _.message
    String.Join("; ", if isNull (box r.error) then messages else Array.append messages [| r.error.text |])

[<Fact>]
let ``checks stay correct while #r adds references`` () =
    let submissions = 30
    let perSubmission = 3
    // Not a new folder for each run: this process keeps the files open, so it cannot delete them.
    let folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "race")).FullName
    let libraries = Array.init (submissions * perSubmission) (writeLibrary folder)
    let s = TestSession()
    // `#I`: the compiler finds RaceDep in the folder.
    let folderPath = folder.Replace("\\", "/")
    s.Run $"#I \"{folderPath}\"\nlet raceValue = 1" |> ignore
    let problems = ConcurrentQueue<string>()
    let mutable loaded = 0
    let mutable stop = false
    let mutable checks = 0

    let checker =
        Thread(fun () ->
            while not (Volatile.Read &stop) do
                let last = Volatile.Read &loaded
                // The newest library: its dependency is not loaded yet.
                let code = if last = 0 then "raceValue + 1" else $"RaceLib{last - 1}.T.Dep().GetHashCode() + RaceLib{last - 1}.T.Get() + raceValue"

                try
                    for d in (wait (s.Check code)).diagnostics do
                        problems.Enqueue $"check of {code}: {d.message}"
                with e ->
                    problems.Enqueue $"check of {code}: {e}"

                checks <- checks + 1)

    checker.Start()

    for n in 0 .. submissions - 1 do
        let mine = [ n * perSubmission .. (n + 1) * perSubmission - 1 ]

        let code =
            String.Join("\n", [
                for i in mine do $"#r \"{libraries[i]}\""
                for i in mine do $"let raceResult{i} = RaceLib{i}.T.Get() + raceValue"
            ])

        let r = s.Run code

        if not r.success then
            problems.Enqueue $"run {n}: {failure r}"
        else
            for i in mine do
                if (s.Value(r, $"raceResult{i}")).text <> string (i + 1) then problems.Enqueue $"run {n}: wrong value"

        Volatile.Write(&loaded, (n + 1) * perSubmission)

        // The code needs the dependency at the same time as the check.
        let r = s.Run $"RaceLib{mine.Head}.T.Dep() |> isNull"
        if not r.success then problems.Enqueue $"dependency {n}: {failure r}"

    Volatile.Write(&stop, true)
    checker.Join()
    Assert.True(checks > 0, "no check ran")
    Assert.True(problems.IsEmpty, String.Join("\n", problems |> Seq.truncate 5))
