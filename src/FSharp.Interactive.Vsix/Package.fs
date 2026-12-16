namespace FSharp.Interactive

open System
open System.ComponentModel.Design
open System.Runtime.InteropServices
open System.Threading
open System.Threading.Tasks

open Microsoft.VisualStudio
open Microsoft.VisualStudio.ComponentModelHost
open Microsoft.VisualStudio.Shell
open Microsoft.VisualStudio.Shell.Interop
open Microsoft.VisualStudio.Text.Classification
open Microsoft.VisualStudio.Text.Editor
open Microsoft.VisualStudio.Utilities.UnifiedSettings

open FSharp.Interactive.Ui

// The service is documented, but its marker type is in VS's internal interop assembly.
[<Guid("e3684f31-344e-42ea-9047-b620fdc7ac25")>]
type internal SVsUnifiedSettingsManager = interface end

module internal PackageIds =
    [<Literal>]
    let Guid = "5d2f8c1a-3b7e-4f60-a9d4-8e1c7b3a2f55"

    /// The Output window: the F# Interactive window docks with it, as the built-in one does.
    [<Literal>]
    let OutputWindow = "34E76E81-EE4A-11D0-AE2E-00A0C90FFFC3"

[<Guid(PackageIds.Guid)>]
[<PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)>]
[<ProvideMenuResource("Menus.ctmenu", 1)>]
// One window for each session (MultiInstances): Visual Studio docks, tabs, floats and restores them.
[<ProvideToolWindow(typeof<InteractiveToolWindow>, MultiInstances = true, Style = VsDockStyle.Tabbed, Window = PackageIds.OutputWindow, Orientation = ToolWindowOrientation.Bottom)>]
[<ProvideSettingsManifest>]
[<ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)>]
type InteractivePackage() =
    inherit AsyncPackage()

    let mutable settings: IDisposable = null

    /// The directory and the file that the solution service gives (or nulls), and whether Visual
    /// Studio is in Open Folder mode. In that mode, the "solution file" is the folder itself.
    let solutionInfo () =
        try
            match Package.GetGlobalService(typeof<SVsSolution>) with
            | :? IVsSolution as solution ->
                let mutable directory = null
                let mutable file = null
                let mutable options = null

                if ErrorHandler.Succeeded(solution.GetSolutionInfo(&directory, &file, &options)) then
                    let mutable openFolder = null

                    let isOpenFolder =
                        ErrorHandler.Succeeded(solution.GetProperty(int __VSPROPID7.VSPROPID_IsInOpenFolderMode, &openFolder))
                        && (match openFolder with :? bool as b -> b | _ -> false)

                    directory, file, isOpenFolder
                else
                    null, null, false
            | _ -> null, null, false
        with _ ->
            null, null, false

    /// Visual Studio opens a solution or a folder now. At the start of Visual Studio, this is true
    /// before the windows come back, and the solution's file and folder are not known yet.
    let solutionOpening () =
        try
            match Package.GetGlobalService(typeof<SVsSolution>) with
            | :? IVsSolution as solution ->
                let mutable opening = null

                ErrorHandler.Succeeded(solution.GetProperty(int __VSPROPID.VSPROPID_IsSolutionOpening, &opening))
                && (match opening with :? bool as b -> b | _ -> false)
            | _ -> false
        with _ ->
            false

    /// The solution or the folder changed: the transcripts of the new place load, the sessions go
    /// to its folder, and the work that waited for the open runs.
    let changed () =
        Log.write "solution changed"
        TranscriptStore.SolutionChanged()

        for session in Sessions.list () do
            session.FollowSolution()

        Sessions.opened ()

    /// A solution or a folder starts to open: the windows show no transcript until it is open, and
    /// the work that needs its place waits (Sessions.whenOpen). Without this, the transcript of the
    /// old place (often the one without a solution, with its errors) showed while the solution
    /// loaded. An open that stops gives no event: a timer looks for its end too. The property must
    /// be false at two ticks, because the open event comes a moment after it changes.
    /// Code that runs during the wait stays in the transcript of the new place.
    let beginOpen () =
        if not (Sessions.waiting ()) then
            Log.write "waiting for the solution or folder to open"
            Sessions.waitForOpen ()
            TranscriptStore.UnloadAll()
            let timer = System.Windows.Threading.DispatcherTimer(Interval = TimeSpan.FromSeconds 0.5)
            let mutable ticks = 0

            timer.Tick.Add(fun _ ->
                if not (Sessions.waiting ()) then
                    timer.Stop()
                else
                    ticks <- (if solutionOpening () then 0 else ticks + 1)

                    if ticks >= 2 then
                        timer.Stop()
                        changed ())

            timer.Start()

    /// The solution file, and in Open Folder mode the folder: the place of the transcripts.
    let solutionPlace () =
        match solutionInfo () with
        | directory, file, true -> null, (if String.IsNullOrEmpty directory then file else directory)
        | _, file, false -> file, null

    /// The folder where a session starts: the solution's folder (or the open folder), else the
    /// user's profile.
    let solutionDirectory () =
        match solutionInfo () with
        | directory, _, _ when not (String.IsNullOrEmpty directory) ->
            // The solution service gives "C:\folder\": the window shows the folder as the host does.
            let trimmed = directory.TrimEnd('\\', '/')
            if trimmed.EndsWith ":" then trimmed + "\\" else trimmed
        | _ -> Environment.GetFolderPath Environment.SpecialFolder.UserProfile

    override this.InitializeAsync(cancellationToken: CancellationToken, _progress: IProgress<ServiceProgressData>) : Task =
        // Protected members cannot be used in the task's closure.
        let joinableTaskFactory = this.JoinableTaskFactory
        let services = this :> IAsyncServiceProvider

        task {
            try
                match! services.GetServiceAsync(typeof<SVsUnifiedSettingsManager>) with
                | :? ISettingsManager as manager -> settings <- Settings.start (manager.GetReader())
                | _ -> Log.write "Unified Settings service unavailable"
            with e ->
                Log.exn "settings" e

            let! commandService = services.GetServiceAsync(typeof<IMenuCommandService>)
            do! joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken)

            // The dispatcher at Normal priority, not SynchronizationContext.Current: here that is the
            // context of the package's joinable task. After the task ends, a post to it waits for
            // the main thread scheduler of VS, about 300 ms, and the output of a cell came late.
            let ui = Windows.Threading.DispatcherSynchronizationContext(Windows.Threading.Dispatcher.CurrentDispatcher)

            // Each session keeps its transcript, and tells the cell bars of the scripts about its runs.
            let create (id: int) =
                let session = SessionManager(ui, id)
                session.InitialDirectory <- Func<string>(solutionDirectory)
                session.CellReplaced.Add FSharp.Interactive.Editor.CellBar.NotifyReplaced
                session.StateChanged.Add(fun _ -> FSharp.Interactive.Editor.CellBar.NotifySessionChanged())

                try
                    TranscriptStore.Start(session, solutionPlace) |> ignore
                with e ->
                    Log.exn "transcript store" e

                session

            Sessions.initialize create

            if solutionOpening () then
                beginOpen ()
            Sessions.Changed.Add(fun () -> TranscriptStore.SessionsChanged())

            try
                let componentModel = Package.GetGlobalService(typeof<SComponentModel>) :?> IComponentModel
                let formatMap = componentModel.GetService<IClassificationFormatMapService>().GetClassificationFormatMap "text"
                let editorFormatMap = componentModel.GetService<IEditorFormatMapService>().GetEditorFormatMap "text"
                let registry = componentModel.GetService<IClassificationTypeRegistryService>()
                let update () = Palette.update formatMap editorFormatMap registry
                update ()
                formatMap.ClassificationFormatMappingChanged.Add(fun _ -> update ())
                editorFormatMap.FormatMappingChanged.Add(fun _ -> update ())

                let options = componentModel.GetService<IEditorOptionsFactoryService>().GlobalOptions
                Palette.updateText options

                options.OptionChanged.Add(fun e ->
                    if Palette.textOptionNames.Contains e.OptionId then
                        Palette.updateText options)
            with e ->
                Log.exn "palette" e

            Sessions.activate (Sessions.get 0)

            try
                // A close can be the first part of an open of another solution or folder, and
                // IsSolutionOpening is still false then. So a close waits too: without an open,
                // the transcripts without a solution load after the timer.
                let closed () =
                    Log.write "solution closed"
                    beginOpen ()

                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnBeforeOpenSolution.Add(fun _ -> beginOpen ())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnBeforeCloseSolution.Add(fun _ -> TranscriptStore.SaveAll())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseSolution.Add(fun _ -> closed ())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenSolution.Add(fun _ -> changed ())
                // Open Folder: a folder has its own transcripts (Transcript.fileForSession).
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnBeforeCloseFolder.Add(fun _ -> TranscriptStore.SaveAll())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseFolder.Add(fun _ -> closed ())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenFolder.Add(fun _ -> changed ())
            with e ->
                Log.exn "solution events" e

            match commandService with
            | :? OleMenuCommandService as service -> Commands.initialize this service
            | _ -> Log.write "no menu command service"

            // After the shell restored its own windows: the session windows come back.
            joinableTaskFactory.StartOnIdle(fun () -> Commands.restoreOpenWindows ()) |> ignore

            Log.write "package initialized"
        }

    /// Visual Studio asks before it closes: from now on a window that closes keeps its session.
    override _.QueryClose(canClose: byref<bool>) =
        ToolWindowIds.shuttingDown <- true
        Commands.saveOpenWindows ()
        TranscriptStore.SaveAll()
        canClose <- true
        VSConstants.S_OK

    override _.Dispose(disposing: bool) =
        if disposing then
            if not (isNull settings) then
                settings.Dispose()

            TranscriptStore.SaveAll()

            for session in Sessions.list () do
                session.Shutdown()

            SessionManager.KillSpare()

        base.Dispose disposing
