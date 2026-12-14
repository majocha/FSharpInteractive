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

    /// The solution file, and in Open Folder mode the folder: the place of the transcripts.
    let solutionPlace () =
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

                    // In Open Folder mode, the "solution file" is the folder itself.
                    if isOpenFolder then
                        null, (if String.IsNullOrEmpty directory then file else directory)
                    else
                        file, null
                else
                    null, null
            | _ -> null, null
        with _ ->
            null, null

    let solutionDirectory () =
        try
            match Package.GetGlobalService(typeof<SVsSolution>) with
            | :? IVsSolution as solution ->
                let mutable directory = null
                let mutable file = null
                let mutable options = null

                if ErrorHandler.Succeeded(solution.GetSolutionInfo(&directory, &file, &options)) && not (String.IsNullOrEmpty directory) then
                    directory
                else
                    Environment.GetFolderPath Environment.SpecialFolder.UserProfile
            | _ -> Environment.GetFolderPath Environment.SpecialFolder.UserProfile
        with _ ->
            Environment.GetFolderPath Environment.SpecialFolder.UserProfile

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

            let ui = SynchronizationContext.Current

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
            with e ->
                Log.exn "palette" e

            Sessions.activate (Sessions.get 0)

            try
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnBeforeCloseSolution.Add(fun _ -> TranscriptStore.SaveAll())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseSolution.Add(fun _ -> TranscriptStore.SolutionChanged())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenSolution.Add(fun _ -> TranscriptStore.SolutionChanged())
                // Open Folder: a folder has its own transcripts (Transcript.fileForSession).
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnBeforeCloseFolder.Add(fun _ -> TranscriptStore.SaveAll())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseFolder.Add(fun _ -> TranscriptStore.SolutionChanged())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenFolder.Add(fun _ -> TranscriptStore.SolutionChanged())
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
