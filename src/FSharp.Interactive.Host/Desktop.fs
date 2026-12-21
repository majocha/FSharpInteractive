/// WinForms in scripts.
/// - The process runs with the Windows Desktop framework (see the project file), and the session
///   references WinForms and finds the other Windows Desktop assemblies by name.
/// - Between cells, the evaluation thread (STA) dispatches window messages, so a window that a cell
///   shows with Show() stays alive and answers, as in the old F# Interactive with --gui+.
/// - WPF does not compile: F# Interactive always references the small WindowsBase of the .NET
///   reference pack (it ignores --noframework), and a #r of WPF's WindowsBase cannot replace it.
module internal FSharp.Interactive.Host.Desktop

open System
open System.IO
open System.Runtime.InteropServices
open System.Threading

/// {dotnet}\packs\{pack}\{version}\ref\{tfm}: the version of the running runtime, else the newest
/// one with its major version.
let private referencePack (pack: string) =
    let runtime = DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory().TrimEnd('\\', '/'))
    let version = runtime.Name
    let packs = Path.Combine(runtime.Parent.Parent.Parent.FullName, "packs", pack)

    let versionOf (d: string) =
        match Version.TryParse(Path.GetFileName(d).Split('-')[0]) with
        | true, v -> v
        | _ -> Version()

    let folder =
        if Directory.Exists(Path.Combine(packs, version)) then
            Some(Path.Combine(packs, version))
        elif Directory.Exists packs then
            let major = version.Split('.')[0] + "."

            Directory.GetDirectories packs
            |> Array.filter (fun d -> Path.GetFileName(d).StartsWith(major, StringComparison.Ordinal))
            |> Array.sortByDescending versionOf
            |> Array.tryHead
        else
            None

    folder
    |> Option.map (fun f -> Path.Combine(f, "ref"))
    |> Option.filter Directory.Exists
    |> Option.bind (fun r -> Directory.GetDirectories r |> Array.sortByDescending (fun d -> Path.GetFileName d) |> Array.tryHead)

/// The options that give the session the Windows Desktop references: its folder, so that
/// `#r "PresentationCore"` finds it by name, and WinForms, which the old F# Interactive referenced by
/// default. None when this process runs without Windows Desktop or its reference pack is missing.
let sessionOptions () : string list =
    let hasDesktop =
        match AppContext.GetData "TRUSTED_PLATFORM_ASSEMBLIES" with
        | :? string as tpa -> tpa.Contains("Microsoft.WindowsDesktop.App", StringComparison.OrdinalIgnoreCase)
        | _ -> false

    match hasDesktop && RuntimeInformation.IsOSPlatform OSPlatform.Windows, referencePack "Microsoft.WindowsDesktop.App.Ref" with
    | true, Some desktop ->
        [ "--lib:" + desktop
          for name in [ "System.Windows.Forms"; "System.Windows.Forms.Primitives"; "System.Drawing.Common" ] do
              let dll = Path.Combine(desktop, name + ".dll")
              if File.Exists dll then "-r:" + dll ]
    | _ -> []

module private Native =
    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type MSG =
        val mutable hwnd: nativeint
        val mutable message: uint32
        val mutable wParam: nativeint
        val mutable lParam: nativeint
        val mutable time: uint32
        val mutable x: int
        val mutable y: int

    [<DllImport("user32.dll")>]
    extern bool PeekMessageW(MSG& msg, nativeint hwnd, uint32 min, uint32 max, uint32 remove)

    [<DllImport("user32.dll")>]
    extern bool TranslateMessage(MSG& msg)

    [<DllImport("user32.dll")>]
    extern nativeint DispatchMessageW(MSG& msg)

    [<DllImport("user32.dll")>]
    extern uint32 MsgWaitForMultipleObjectsEx(uint32 count, nativeint[] handles, uint32 milliseconds, uint32 wakeMask, uint32 flags)

let private QS_ALLINPUT = 0x04FFu
let private MWMO_INPUTAVAILABLE = 0x0004u
let private PM_REMOVE = 0x0001u
let private INFINITE = 0xFFFFFFFFu

/// Waits until `signal` is set, and dispatches the window messages of this thread meanwhile. It
/// examines the signal after each message: a form that calls Invalidate in its Paint handler always
/// has one more message, and the next job must start.
let waitDispatching (signal: WaitHandle) =
    if not (RuntimeInformation.IsOSPlatform OSPlatform.Windows) then
        signal.WaitOne() |> ignore
    else
        let handles = [| signal.SafeWaitHandle.DangerousGetHandle() |]
        let mutable signalled = false

        while not signalled do
            match Native.MsgWaitForMultipleObjectsEx(1u, handles, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE) with
            | 0u -> signalled <- true
            | 1u ->
                let mutable msg = Native.MSG()

                while not signalled && Native.PeekMessageW(&msg, 0n, 0u, 0u, PM_REMOVE) do
                    Native.TranslateMessage(&msg) |> ignore
                    Native.DispatchMessageW(&msg) |> ignore
                    signalled <- signal.WaitOne 0
            | _ -> signalled <- signal.WaitOne 0 || (Thread.Sleep 10; false)
