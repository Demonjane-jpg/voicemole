using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Voicemole.App;

// This is app-level source review, not a Windows permission request.
public sealed class SourceImportWindow : Window
{
    internal readonly TextBox Link = new() { MinHeight = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    internal readonly TextBox Details = new() { MinHeight = 60, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    internal readonly ComboBox Origin = new() { ItemsSource = new[] { "My own recordings", "Permission or license", "Public domain", "Import for review; permission pending" }, SelectedIndex = 3 };
    internal readonly CheckBox Confirm = new() { Content = "I want to download / process these selected sources locally.", Margin = new Thickness(0, 12, 0, 12) };
    internal readonly TextBlock Notice = new() { TextWrapping = TextWrapping.Wrap };
    internal readonly Button ImportButton = new() { Content = "Import and transcribe", IsDefault = true };
    internal readonly Button CancelButton = new() { Content = "Cancel", IsCancel = true };
    public string SourceDetails => Origin.SelectedItem + (string.IsNullOrWhiteSpace(Details.Text) ? "" : ": " + Details.Text.Trim());
    public string[] Links => Link.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public bool Accepted { get; private set; }
    public SourceImportWindow(bool askLink, string details = "")
    {
        Title = askLink ? "Import a voice from a link" : "Import sources into Voicemole";
        Width = 610; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        UseLayoutRounding = true; TextOptions.SetTextFormattingMode(this, System.Windows.Media.TextFormattingMode.Display);
        SetResourceReference(BackgroundProperty, "BackdropBrush"); SetResourceReference(ForegroundProperty, "InkBrush");
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new TextBlock { Text = "Voicemole fills in the transcript for you.", FontSize = 22, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "Originals and source links are retained. This dialog records source information inside the app; there is no Windows permission popup. Training still requires dataset review.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        if (askLink) { body.Children.Add(new TextBlock { Text = "Public YouTube or direct audio/video URL · one per line" }); body.Children.Add(Link); }
        body.Children.Add(new TextBlock { Text = "Source origin" }); body.Children.Add(Origin);
        body.Children.Add(new TextBlock { Text = "Optional source / license details" }); Details.Text = details; body.Children.Add(Details);
        body.Children.Add(Confirm); body.Children.Add(Notice);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(CancelButton); buttons.Children.Add(ImportButton); body.Children.Add(buttons); Content = body;
        ImportButton.Click += (_, _) =>
        {
            if (!Confirm.IsChecked.GetValueOrDefault()) { Notice.Text = "Confirm the selected import to continue."; return; }
            if (askLink && (Links.Length == 0 || Links.Any(link => !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))))
            { Notice.Text = "Enter a public YouTube or direct audio/video URL."; return; }
            Accepted = true; DialogResult = true;
        };
    }
}
