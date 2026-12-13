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
[<ProvideToolWindow(typeof<InteractiveToolWindow>, Style = VsDockStyle.Tabbed, Window = PackageIds.OutputWindow, Orientation = ToolWindowOrientation.Bottom)>]
[<ProvideSettingsManifest>]
[<ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)>]
type InteractivePackage() =
    inherit AsyncPackage()

    let mutable settings: IDisposable = null

    let solutionFile () =
        try
            match Package.GetGlobalService(typeof<SVsSolution>) with
            | :? IVsSolution as solution ->
                let mutable directory = null
                let mutable file = null
                let mutable options = null

                if ErrorHandler.Succeeded(solution.GetSolutionInfo(&directory, &file, &options)) then file else null
            | _ -> null
        with _ ->
            null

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

            let session = SessionManager(SynchronizationContext.Current)
            session.InitialDirectory <- Func<string>(solutionDirectory)
            SessionManager.Instance <- session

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

            try
                let store = TranscriptStore.Start(session, solutionFile)
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnBeforeCloseSolution.Add(fun _ -> store.SaveNow())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterCloseSolution.Add(fun _ -> store.SolutionChanged())
                Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenSolution.Add(fun _ -> store.SolutionChanged())
            with e ->
                Log.exn "transcript store" e

            match commandService with
            | :? OleMenuCommandService as service -> Commands.initialize this service
            | _ -> Log.write "no menu command service"

            Log.write "package initialized"
        }

    override _.Dispose(disposing: bool) =
        if disposing then
            if not (isNull settings) then
                settings.Dispose()

            match TranscriptStore.Instance with
            | null -> ()
            | store -> store.SaveNow()

            match SessionManager.Instance with
            | null -> ()
            | session -> session.Shutdown()

        base.Dispose disposing
