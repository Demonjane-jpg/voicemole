using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Voicemole.Core;
namespace Voicemole.App;
public partial class MainWindow
{
    private async Task VerifyThemeControls()
    {
        // Run only against an isolated, empty QA workspace so preference tests cannot
        // alter someone's live voice library or current theme.
        if (!File.Exists(Path.Combine(store.Root, "theme-qa.marker"))) throw new InvalidOperationException("Theme checks require an isolated QA workspace.");
        var checks = new Dictionary<string, bool>();
        Nav6.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        checks["navigation_rail_opens_settings"] = Screens.SelectedIndex == 6;
        Nav0.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        checks["navigation_rail_opens_live"] = Screens.SelectedIndex == 0;
        UpdateLiveControls();
        checks["live_preflight_blocks_missing_reference"] = !StartLiveButton.IsEnabled;
        checks["exports_require_a_result"] = !ExportResultButton.IsEnabled && !PlayResultButton.IsEnabled;
        ApplyTheme("Light", false);
        ThemeToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        checks["header_toggle_selects_dark"] = ThemeManager.IsDark && ThemePicker.SelectedIndex == 1;
        checks["dark_preference_saved"] = new LibraryStore(store.Root).Settings.Theme == "Dark";
        Screens.SelectedIndex = 6; UpdateLayout();
        ThemePicker.IsDropDownOpen = true; await Task.Delay(100);
        checks["theme_dropdown_opens"] = ThemePicker.Template.FindName("PART_Popup", ThemePicker) is System.Windows.Controls.Primitives.Popup { IsOpen: true, Child: not null };
        ThemePicker.IsDropDownOpen = false;
        ThemePicker.SelectedIndex = 0;
        checks["settings_picker_selects_light"] = !ThemeManager.IsDark && new LibraryStore(store.Root).Settings.Theme == "Light";
        ThemePicker.SelectedIndex = 1;
        checks["settings_picker_selects_dark"] = ThemeManager.IsDark && new LibraryStore(store.Root).Settings.Theme == "Dark";
        checks["palette_dictionary_count_stays_bounded"] = Application.Current.Resources.MergedDictionaries.Count == 2;
        Screens.SelectedIndex = 0; LivePerformanceExpander.IsExpanded = true; UpdateLayout();
        double original = DiffusionSteps.Value;
        System.Windows.Input.RoutedCommand command = Slider.IncreaseLarge;
        command.Execute(null, DiffusionSteps);
        checks["themed_slider_command_changes_value"] = DiffusionSteps.Value > original;
        DiffusionSteps.Value = original;
        LivePerformanceExpander.IsExpanded = false;
        checks["dark_input_text_has_contrast"] = ThemeContrast("InkBrush", "InputBrush") >= 4.5;
        checks["dark_secondary_text_has_contrast"] = ThemeContrast("MutedBrush", "PanelBrush") >= 4.5;
        ApplyTheme("Light", true);
        checks["light_input_text_has_contrast"] = ThemeContrast("InkBrush", "InputBrush") >= 4.5;
        checks["light_secondary_text_has_contrast"] = ThemeContrast("MutedBrush", "PanelBrush") >= 4.5;
        double originalWidth = Width, originalHeight = Height;
        Width = MinWidth; Height = MinHeight; UpdateLayout(); await Task.Delay(100); UpdateLayout();
        Rect liveBounds = StartLiveButton.TransformToAncestor(RootLayout).TransformBounds(new Rect(0, 0, StartLiveButton.ActualWidth, StartLiveButton.ActualHeight));
        checks["live_action_visible_at_minimum_window_size"] = new Rect(0, 0, RootLayout.ActualWidth, RootLayout.ActualHeight).Contains(liveBounds);
        Rect transportBounds = LiveTransport.TransformToAncestor(RootLayout).TransformBounds(new Rect(0, 0, LiveTransport.ActualWidth, LiveTransport.ActualHeight));
        bool MeterVisible(ProgressBar meter)
        {
            Rect bounds = meter.TransformToAncestor(RootLayout).TransformBounds(new Rect(0, 0, meter.ActualWidth, meter.ActualHeight));
            return bounds.Width > 0 && bounds.Height > 0 && bounds.Bottom < transportBounds.Top - 10 && new Rect(0, 0, RootLayout.ActualWidth, RootLayout.ActualHeight).Contains(bounds);
        }
        bool HeaderFits(TextBlock label,Border header) => new Rect(0,0,header.ActualWidth,header.ActualHeight).Contains(label.TransformToAncestor(header).TransformBounds(new Rect(0,0,label.ActualWidth,label.ActualHeight)));
        checks["device_header_glyphs_fit_compact_cards"] = HeaderFits(MicHeaderLabel,MicCardHeader)&&HeaderFits(OutputHeaderLabel,OutputCardHeader);
        checks["input_meter_visible_at_minimum_window_size"] = MeterVisible(InputMeter);
        checks["output_meter_visible_at_minimum_window_size"] = MeterVisible(OutputMeter);
        Rect navigationBounds = Nav6.TransformToAncestor(NavigationRail).TransformBounds(new Rect(0, 0, Nav6.ActualWidth, Nav6.ActualHeight));
        checks["settings_navigation_fits_minimum_window_size"] = navigationBounds.Bottom < NavigationRail.ActualHeight - 24;
        Width = originalWidth; Height = originalHeight; UpdateLayout();
        Screens.SelectedIndex=3;UpdateLayout();await Task.Delay(100);UpdateLayout();
        var remove=AuditChildren<Button>(this).First(button=>button.Content is string text&&text=="Remove selected reference");
        Rect editorAction=remove.TransformToAncestor(Screens).TransformBounds(new Rect(0,0,remove.ActualWidth,remove.ActualHeight));
        checks["reference_editor_actions_visible_at_default_size"]=new Rect(0,0,Screens.ActualWidth,Screens.ActualHeight).Contains(editorAction);
        bool HeadlinesFit()
        {
            var area=new Rect(0,0,DashboardHeader.ActualWidth,DashboardHeader.ActualHeight);
            return new[]{PageHeadline,PageEyebrow}.All(text=>area.Contains(text.TransformToAncestor(DashboardHeader).TransformBounds(new Rect(0,0,text.ActualWidth,text.ActualHeight))));
        }
        Width=MinWidth;Height=MinHeight;bool compactHeaders=true;
        for(int index=0;index<Screens.Items.Count;index++){Screens.SelectedIndex=index;UpdateLayout();compactHeaders&=HeadlinesFit();}
        checks["all_compact_page_headings_fit_banner"]=compactHeaders;
        Height=originalHeight;bool narrowHeaders=true;
        for(int index=0;index<Screens.Items.Count;index++){Screens.SelectedIndex=index;UpdateLayout();narrowHeaders&=HeadlinesFit();}
        checks["all_narrow_tall_page_headings_fit_banner"]=narrowHeaders;
        Width=originalWidth;Height=originalHeight;Screens.SelectedIndex=0;UpdateLayout();
        bool ControlHit(FrameworkElement control)
        {
            var bounds = control.TransformToAncestor(RootLayout).TransformBounds(new Rect(0,0,control.ActualWidth,control.ActualHeight));
            var hit = RootLayout.InputHitTest(new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2)) as DependencyObject;
            while(hit != null) { if(ReferenceEquals(hit,control))return true; hit=System.Windows.Media.VisualTreeHelper.GetParent(hit); }
            return false;
        }
        Screens.SelectedIndex=3;UpdateLayout();
        checks["all_reference_editor_fields_have_native_content_hosts"] = new[]{VoiceName,ReferenceTranscript,ProvenanceText}.All(field => { field.ApplyTemplate(); return field.Template.FindName("PART_ContentHost",field) is ScrollViewer; });
        checks["artwork_does_not_intercept_editor_inputs"] = new[]{VoiceName,ReferenceTranscript,ProvenanceText}.All(ControlHit);
        checks["artwork_does_not_intercept_library_actions"] = new[]{NewVoiceButton,AddReferenceButton,SaveProfileButton,ReferenceDropButton}.All(ControlHit);
        string previousName=VoiceName.Text,previousTranscript=ReferenceTranscript.Text,previousPermission=ProvenanceText.Text;
        VoiceName.Focus(); VoiceName.SelectedText="Native editable voice";
        ReferenceTranscript.Text="A quiet breath. The last word finishes.";ProvenanceText.Text="Synthetic UI fixture";
        checks["reference_fields_accept_and_retain_native_text"] = VoiceName.Text.Contains("Native editable voice")&&ReferenceTranscript.Text.EndsWith("finishes.")&&ProvenanceText.Text=="Synthetic UI fixture";
        VoiceName.Text=previousName;ReferenceTranscript.Text=previousTranscript;ProvenanceText.Text=previousPermission;
        VoicePicker.IsDropDownOpen=true;await Task.Delay(80);
        checks["reference_voice_picker_opens_native_popup"] = VoicePicker.Template.FindName("PART_Popup",VoicePicker) is System.Windows.Controls.Primitives.Popup{IsOpen:true};
        VoicePicker.IsDropDownOpen=false;
        checks["empty_playback_shows_no_fabricated_duration"] = PreviewSignal.DurationSeconds==0&&!PlayResultButton.IsEnabled&&!ListenResultButton.IsEnabled;
        Width=MinWidth;Height=MinHeight;UpdateLayout();
        bool AllInputBounds() => new FrameworkElement[]{VoiceName,ReferenceTranscript,ProvenanceText,VoicePicker}.All(control=>new Rect(0,0,RootLayout.ActualWidth,RootLayout.ActualHeight).Contains(control.TransformToAncestor(RootLayout).TransformBounds(new Rect(0,0,control.ActualWidth,control.ActualHeight))));
        checks["reference_inputs_fit_scaled_minimum_window"] = AllInputBounds();
        checks["scaled_minimum_editor_inputs_remain_clickable"] = new[]{VoiceName,ReferenceTranscript,ProvenanceText}.All(ControlHit);
        var inputHost=VoiceName.Template.FindName("PART_ContentHost",VoiceName) as FrameworkElement;
        double GlyphScale(FrameworkElement element){var transform=element.TransformToAncestor(RootLayout);return (transform.Transform(new Point(1,0))-transform.Transform(new Point())).Length;}
        checks["compact_input_glyphs_are_unscaled_and_readable"] = inputHost!=null&&VoiceName.FontSize>=11&&Math.Abs(GlyphScale(inputHost)-1)<.01;
        var captionButtons=AuditChildren<Button>(this).Where(button=>ReferenceSkin.GetCaption(button)!=null).ToArray();
        checks["skinned_buttons_have_native_text_labels"] = captionButtons.Length>=10&&captionButtons.All(button=>{button.ApplyTemplate();return button.Template.FindName("NativeCaption",button) is ReferenceCaption caption&&caption.NativeText.Text==ReferenceSkin.GetCaption(button)&&caption.NativeText.FontFamily.Source=="Segoe UI";});
        checks["native_labels_use_display_text_metrics_without_bitmap_caching"] = captionButtons.All(button=>button.Template.FindName("NativeCaption",button) is ReferenceCaption caption&&System.Windows.Media.TextOptions.GetTextFormattingMode(caption.NativeText)==System.Windows.Media.TextFormattingMode.Display&&caption.CacheMode==null&&caption.NativeText.CacheMode==null);
        var chromeButtons=new[]{ChromeMinimizeButton,ChromeMaximizeButton,ChromeCloseButton};
        checks["window_controls_share_size_and_baseline"] = chromeButtons.All(button=>Math.Abs(button.ActualWidth-chromeButtons[0].ActualWidth)<.1&&Math.Abs(button.ActualHeight-chromeButtons[0].ActualHeight)<.1&&Math.Abs(Canvas.GetTop(button)-Canvas.GetTop(chromeButtons[0]))<.1);
        var scrollStyle=Application.Current.TryFindResource(typeof(System.Windows.Controls.Primitives.ScrollBar)) as Style;
        checks["scrollbars_use_compact_theme_track"] = scrollStyle?.Setters.OfType<Setter>().FirstOrDefault(setter=>setter.Property==FrameworkElement.WidthProperty)?.Value is double width&&width<=8;
        var menuStyle=Application.Current.TryFindResource(typeof(ContextMenu)) as Style;
        var itemStyle=Application.Current.TryFindResource(typeof(MenuItem)) as Style;
        checks["context_menu_rows_are_wide_and_tall_enough"] = menuStyle?.Setters.OfType<Setter>().FirstOrDefault(setter=>setter.Property==FrameworkElement.MinWidthProperty)?.Value is double menuWidth&&menuWidth>=200&&itemStyle?.Setters.OfType<Setter>().FirstOrDefault(setter=>setter.Property==FrameworkElement.MinWidthProperty)?.Value is double itemWidth&&itemWidth>=200;
        checks["compact_button_glyphs_are_unscaled_and_readable"] = captionButtons.Where(button=>button.IsVisible).All(button=>button.Template.FindName("NativeCaption",button) is ReferenceCaption caption&&caption.NativeText.FontSize>=10&&Math.Abs(GlyphScale(caption.NativeText)-1)<.01);
        checks["pixel_alignment_enabled_for_window_and_live_text"] = UseLayoutRounding&&SnapsToDevicePixels&&System.Windows.Media.TextOptions.GetTextFormattingMode(VoiceName)==System.Windows.Media.TextFormattingMode.Display;
        checks["raster_ui_lettering_is_replaced_in_both_themes"] = ReferenceBackdrop.ClearLabels&&DynamicHeaderCopy.Opacity==1;
        checks["captions_and_voice_hint_have_transparent_backgrounds"] = VoiceHint.Background==null&&captionButtons.All(button=>button.Template.FindName("NativeCaption",button) is ReferenceCaption caption&&caption.Background==null&&caption.NativeText.Background==null);
        checks["text_free_artwork_matches_design_coordinates"] = ReferenceBackdrop.Source is { PixelWidth:1672,PixelHeight:941 };
        Width=originalWidth;Height=originalHeight;Screens.SelectedIndex=0;UpdateLayout();
        JsonData.Save(Path.Combine(store.Root, "artifacts/theme-checks.json"), new { passed = checks.Values.All(v => v), checks });
    }
}
