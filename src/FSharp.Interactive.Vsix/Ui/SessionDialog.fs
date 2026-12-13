/// The dialog for the name and the options of a session.
module FSharp.Interactive.Ui.SessionDialog

open System.Windows
open System.Windows.Controls
open System.Windows.Markup

open Microsoft.VisualStudio.PlatformUI

let private layout =
    $"""
<vsshell:DialogWindow {Controls.xmlns}
    xmlns:shell="clr-namespace:Microsoft.VisualStudio.Shell;assembly=Microsoft.VisualStudio.Shell.15.0"
    Width="480" SizeToContent="Height" ResizeMode="NoResize" WindowStartupLocation="CenterOwner" ShowInTaskbar="False"
    HasMinimizeButton="False" HasMaximizeButton="False"
    Background="{{DynamicResource {{x:Static vsshell:ThemedDialogColors.WindowPanelBrushKey}}}}"
    Foreground="{{DynamicResource {{x:Static vsshell:ThemedDialogColors.WindowPanelTextBrushKey}}}}">
  <StackPanel Margin="16">
    <Label Content="_Name" Target="{{Binding ElementName=NameBox}}" Padding="0,0,0,4"
           Foreground="{{DynamicResource {{x:Static vsshell:ThemedDialogColors.WindowPanelTextBrushKey}}}}"/>
    <TextBox x:Name="NameBox" Padding="3" Margin="0,0,0,12" Style="{{DynamicResource {{x:Static shell:VsResourceKeys.TextBoxStyleKey}}}}"/>
    <Label Content="More F# Interactive _options for this session" Target="{{Binding ElementName=OptionsBox}}" Padding="0,0,0,4"
           Foreground="{{DynamicResource {{x:Static vsshell:ThemedDialogColors.WindowPanelTextBrushKey}}}}"/>
    <TextBox x:Name="OptionsBox" Padding="3" FontFamily="Consolas" Style="{{DynamicResource {{x:Static shell:VsResourceKeys.TextBoxStyleKey}}}}"/>
    <TextBlock x:Name="Note" TextWrapping="Wrap" Opacity="0.75" Margin="0,4,0,0"
               Text="As on the dotnet fsi command line, for example --langversion:preview. The options in the settings apply to all the sessions."/>
    <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,16,0,0">
      <Button x:Name="OkButton" IsDefault="True" MinWidth="80" Margin="0,0,8,0" Padding="8,3"
              Style="{{DynamicResource {{x:Static shell:VsResourceKeys.ButtonStyleKey}}}}"/>
      <Button Content="Cancel" IsCancel="True" MinWidth="80" Padding="8,3"
              Style="{{DynamicResource {{x:Static shell:VsResourceKeys.ButtonStyleKey}}}}"/>
    </StackPanel>
  </StackPanel>
</vsshell:DialogWindow>"""

/// Asks for the name and the options of a session. `note` tells when the options apply.
/// None when the user cancels.
let show (title: string) (ok: string) (name: string) (options: string) (note: string) : (string * string) option =
    let dialog = XamlReader.Parse layout :?> DialogWindow
    let find (n: string) = dialog.FindName n
    let nameBox = find "NameBox" :?> TextBox
    let optionsBox = find "OptionsBox" :?> TextBox
    let okButton = find "OkButton" :?> Button
    let noteText = find "Note" :?> TextBlock
    dialog.Title <- title
    okButton.Content <- ok
    nameBox.Text <- name
    optionsBox.Text <- options

    if not (System.String.IsNullOrEmpty note) then
        noteText.Text <- noteText.Text + " " + note

    okButton.Click.Add(fun _ -> dialog.DialogResult <- System.Nullable true)

    dialog.Loaded.Add(fun _ ->
        nameBox.Focus() |> ignore
        nameBox.SelectAll())

    if dialog.ShowModal() = System.Nullable true then Some(nameBox.Text.Trim(), optionsBox.Text.Trim()) else None
