using System.Collections.ObjectModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json;
using ChustaFlorg.Models;
using ChustaFlorg.Services;

#if WINDOWS
using Windows.Storage;
using Windows.Storage.Pickers;
#endif

namespace ChustaFlorg;

public partial class MainPage : ContentPage
{
    private readonly ObservableCollection<Slide> _slides = new();
    private readonly ObservableCollection<MediaLibraryItem> _mediaAssets = new();
    private MediaLibraryItem? _selectedMedia;
    private sealed class MediaLibraryItem
    {
        public string Name { get; init; } = string.Empty;
        public string Path { get; init; } = string.Empty;
        public string Kind { get; init; } = string.Empty;
        public string Icon => Kind switch { "Image" => "▧", "Video" => "▶", "Audio" => "♫", _ => "•" };
    }
    private readonly ProjectService _projectService = new();
    private readonly ReliabilityService _reliabilityService = new();
    private readonly ProjectTransferService _transferService = new();
    private PresentationProject _project = new();
    private bool _loadingEditor;
    private SlideTextElement? _selectedCustomText;
    private readonly Dictionary<Guid, Border> _customTextViews = new();
    private readonly Dictionary<Guid, WebView> _customCanvasEditors = new();
    private readonly Dictionary<string, string> _canvasEditorCache = new();
    private readonly HashSet<WebView> _canvasEditorsReady = new();
    private readonly Dictionary<Guid, double> _customResizeStartWidth = new();
    private readonly Dictionary<Guid, double> _customResizeStartHeight = new();
    private readonly Dictionary<Guid, double> _customDragStartX = new();
    private readonly Dictionary<Guid, double> _customDragStartY = new();
    private string _selectedTextElement = "Title";
    private double _dragStartX;
    private double _dragStartY;
    private double _resizeStartWidth;
    private double _resizeStartHeight;
    private bool _recoveryChecked;
    private bool? _compactLayout;
    private int _selectedIndex;
    private CancellationTokenSource? _autosaveCts;
    private LiveProductionSession? _activeSession;
    private RemoteControlService? _remoteServer;
    private string? _remoteBaseUrl;
    private string? _remotePin;
    private readonly HttpClient _remoteHttp = new() { Timeout = TimeSpan.FromSeconds(3) };

    public MainPage()
    {
        InitializeComponent();
        PreviewTitleEditor.Navigated += OnTitleCanvasEditorNavigated;
        PreviewBodyEditor.Navigated += OnBodyCanvasEditorNavigated;
        foreach (var slide in _project.Slides)
            _slides.Add(slide);

        SlidesList.ItemsSource = _slides;
        MediaAssetsView.ItemsSource = _mediaAssets;
        BibleContentHost.Content = new BiblePage(AddSlidesToPlaylist);
        WorshipContentHost.Content = new WorshipPage(AddSlidesToPlaylist);
        ApplicationThemePicker.ItemsSource = ApplicationThemeService.ThemeNames.ToList();
        TextElementPicker.ItemsSource = new[] { "Titre", "Contenu", "Texte ajouté" };
        FontFamilyPicker.ItemsSource = new[] { "Arial", "Verdana", "Georgia", "Times New Roman", "Courier New" };
        ApplicationThemePicker.SelectedItem = ApplicationThemeService.GetSavedThemeName();
        ApplyApplicationTheme(ApplicationThemePicker.SelectedItem as string ?? "Default");
        LoadMediaLibrary();
        SlidesList.SelectedItem = _slides.FirstOrDefault();
        UpdatePreview();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_recoveryChecked)
            return;

        _recoveryChecked = true;
        var recoveryPath = _reliabilityService.AutosavePath;
        var latestBackup = _reliabilityService.GetLatestBackupPath();
        var hasAutosave = File.Exists(recoveryPath);
        if (!hasAutosave && latestBackup is null)
            return;

        var prompt = hasAutosave
            ? "Une sauvegarde automatique a été trouvée. Voulez-vous la restaurer ?"
            : "L'autosauvegarde est absente. Une sauvegarde de secours existe. Voulez-vous la restaurer ?";
        if (!await DisplayAlert("Récupération", prompt, "Restaurer", "Ignorer"))
            return;

        try
        {
            if (hasAutosave)
            {
                try
                {
                    await LoadProjectFromPathAsync(recoveryPath);
                    SetStatus("Sauvegarde automatique récupérée.");
                    return;
                }
                catch (Exception autosaveError)
                {
                    _reliabilityService.LogError("Recovery / autosave", autosaveError);
                    latestBackup = _reliabilityService.GetLatestBackupPath();
                    if (latestBackup is null)
                        throw;
                }
            }

            await using (var backupValidation = File.OpenRead(latestBackup!))
                _ = await _projectService.LoadAsync(backupValidation);
            await _reliabilityService.RestoreBackupAsync(latestBackup!, recoveryPath);
            await LoadProjectFromPathAsync(recoveryPath);
            SetStatus("Sauvegarde de secours restaurée.");
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Recovery", ex);
            SetStatus("Récupération impossible. Consultez Fiabilité > Diagnostics.");
        }
    }

    private async Task LoadProjectFromPathAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        _project = await _projectService.LoadAsync(stream);
        _slides.Clear();
        foreach (var slide in _project.Slides)
            _slides.Add(slide);
        if (_slides.Count == 0)
            _slides.Add(new Slide());
        _selectedIndex = 0;
        SlidesList.SelectedItem = _slides[0];
        UpdatePreview();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (Workspace is null || width <= 0)
            return;

        var compact = width < 850;
        Workspace.HeightRequest = compact ? 960 : Math.Max(600, height - 90);
        if (_compactLayout == compact)
            return;
        _compactLayout = compact;

        Workspace.ColumnDefinitions.Clear();
        Workspace.RowDefinitions.Clear();
        RightToolsPanel.ColumnDefinitions.Clear();
        RightToolsPanel.RowDefinitions.Clear();
        if (compact)
        {
            Workspace.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Workspace.RowDefinitions.Add(new RowDefinition(new GridLength(210)));
            Workspace.RowDefinitions.Add(new RowDefinition(new GridLength(390)));
            Workspace.RowDefinitions.Add(new RowDefinition(new GridLength(390)));
            Grid.SetColumn(PlaylistPanel, 0);
            Grid.SetRow(PlaylistPanel, 0);
            Grid.SetColumn(PreviewPanel, 0);
            Grid.SetRow(PreviewPanel, 1);
            Grid.SetColumn(RightToolsPanel, 0);
            Grid.SetRow(RightToolsPanel, 2);

            RightToolsPanel.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            RightToolsPanel.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            Grid.SetRow(RightPanelHost, 0);
            Grid.SetColumn(RightPanelHost, 0);
            RightPanelHost.Margin = new Thickness(0);
        }
        else
        {
            Workspace.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            Workspace.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(220)));
            Workspace.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Workspace.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(340)));
            Grid.SetRow(PlaylistPanel, 0);
            Grid.SetColumn(PlaylistPanel, 0);
            Grid.SetRow(PreviewPanel, 0);
            Grid.SetColumn(PreviewPanel, 1);
            Grid.SetRow(RightToolsPanel, 0);
            Grid.SetColumn(RightToolsPanel, 2);

            RightToolsPanel.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            RightToolsPanel.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            Grid.SetRow(RightPanelHost, 0);
            Grid.SetColumn(RightPanelHost, 0);
            RightPanelHost.Margin = new Thickness(0);
        }
    }

    private void OnSlideSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (SlidesList.SelectedItem is not Slide slide)
            return;

        _selectedIndex = _slides.IndexOf(slide);
        _selectedCustomText = null;
        _selectedTextElement = "Title";
        _loadingEditor = true;
        TitleEditor.Text = slide.Title;
        BodyEditor.Text = slide.Body;
        TransitionPicker.SelectedItem = slide.Transition;
        TextElementPicker.SelectedItem = "Titre";
        RichTextEditorWebView.Source = new HtmlWebViewSource { Html = BuildRichTextEditorHtml(string.Empty) };
        LoadSelectedTextStyle(slide);
        _loadingEditor = false;
        UpdatePreview();
    }

    private void OnEditorChanged(object? sender, EventArgs e)
    {
        if (_loadingEditor || SlidesList.SelectedItem is not Slide slide)
            return;

        slide.Title = TitleEditor.Text ?? string.Empty;
        slide.Body = BodyEditor.Text ?? string.Empty;
        UpdatePreview();
        SlidesList.ItemsSource = null;
        SlidesList.ItemsSource = _slides;
        SlidesList.SelectedItem = slide;
        ScheduleAutosave();
    }

    private void LoadSelectedTextStyle(Slide slide)
    {
        var isTitle = _selectedTextElement == "Title";
        if (_selectedTextElement == "Custom" && _selectedCustomText is not null)
        {
            FontFamilyPicker.SelectedItem = _selectedCustomText.FontFamily;
            TextColorEditor.Text = _selectedCustomText.TextColor;
            FontSizeSlider.Value = Math.Clamp(_selectedCustomText.FontSize, 12, 96);
            FontSizeValueLabel.Text = $"{FontSizeSlider.Value:0} pt";
            TextAlignmentPicker.SelectedItem = _selectedCustomText.Alignment;
            RichTextEditorWebView.Source = new HtmlWebViewSource { Html = BuildRichTextEditorHtml(_selectedCustomText.HtmlContent ?? WebUtility.HtmlEncode(_selectedCustomText.Text)) };
            return;
        }
        FontFamilyPicker.SelectedItem = isTitle ? slide.TitleFontFamily : slide.BodyFontFamily;
        TextColorEditor.Text = isTitle ? slide.TitleTextColor : slide.BodyTextColor;
        FontSizeSlider.Value = Math.Clamp(isTitle ? slide.TitleFontSize : slide.BodyFontSize, 12, 96);
        FontSizeValueLabel.Text = $"{FontSizeSlider.Value:0} pt";
        TextAlignmentPicker.SelectedItem = isTitle ? slide.TitleAlignment : slide.BodyAlignment;
    }

    private string BuildRichTextEditorHtml(string initialHtml)
    {
        return $@"<!DOCTYPE html><html><head><meta name='viewport' content='width=device-width, initial-scale=1'>
<style>
*{{box-sizing:border-box}} body{{margin:0;padding:8px;background:#1A2435;color:#fff;font-family:Arial,sans-serif}}
.toolbar{{display:flex;gap:7px;margin-bottom:8px;align-items:center;flex-wrap:wrap}}
button{{background:#263246;color:white;border:1px solid #64748b;border-radius:5px;padding:8px 12px;cursor:pointer}}
button:active{{background:#7A1F3D}} #save{{background:#7A1F3D;border-color:#D8B46A}}
#editor{{min-height:100px;padding:10px;border:1px solid #64748b;border-radius:5px;outline:none;white-space:pre-wrap;overflow-wrap:anywhere;cursor:text;user-select:text;-webkit-user-select:text}}
#editor:focus{{border-color:#D8B46A}} .hint{{font-size:11px;color:#cbd5e1;margin:0 0 7px}}
input{{width:32px;height:32px;vertical-align:middle;cursor:pointer}}
</style></head><body>
<p class='hint'>Cliquez dans le texte, faites glisser la souris pour sélectionner un mot, puis choisissez son format.</p>
<div class='toolbar'>
<button type='button' onmousedown='event.preventDefault()' onclick=""format('bold')""><b>G</b> Gras</button>
<button type='button' onmousedown='event.preventDefault()' onclick=""format('italic')""><i>I</i> Italique</button>
<label title='Couleur de la sélection'>🎨 <input id='textColor' type='color' value='#ffffff' onchange='applyColor(this.value)'></label>
<button id='save' type='button' onclick='saveText()'>Enregistrer</button>
</div>
<div id='editor' contenteditable='true' spellcheck='true'>{initialHtml}</div>
<script>
const editor=document.getElementById('editor');
let savedRange=null;
function rememberSelection(){{const selection=window.getSelection();if(selection&&selection.rangeCount&&editor.contains(selection.anchorNode))savedRange=selection.getRangeAt(0).cloneRange();}}
function restoreSelection(){{if(!savedRange)return;editor.focus();const selection=window.getSelection();selection.removeAllRanges();selection.addRange(savedRange);}}
function format(command){{restoreSelection();document.execCommand(command,false,null);rememberSelection();}}
function applyColor(color){{restoreSelection();document.execCommand('foreColor',false,color);rememberSelection();}}
document.addEventListener('selectionchange',rememberSelection);
editor.addEventListener('mouseup',rememberSelection);
editor.addEventListener('keyup',rememberSelection);
function saveText(){{const html=encodeURIComponent(editor.innerHTML);window.location.href='chustaflorg://update?html='+html;}}
</script></body></html>";
    }



    private static void ApplyNativeWebViewBackground(WebView webView, Color background)
    {
        webView.BackgroundColor = background;
#if WINDOWS
        if (webView.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.WebView2 nativeWebView)
        {
            nativeWebView.DefaultBackgroundColor = Windows.UI.Color.FromArgb(
                (byte)(background.Alpha * 255),
                (byte)(background.Red * 255),
                (byte)(background.Green * 255),
                (byte)(background.Blue * 255));
        }
#endif
    }

    // Éditeur riche directement dans la diapositive : la sélection à la souris reste possible.
    private static string BuildCanvasEditorHtml(string html, string fontFamily, double fontSize, string color, string alignment, string target, string slideBackgroundColor, bool hasBackgroundImage)
    {
        var safeFont = WebUtility.HtmlEncode(fontFamily);
        var safeColor = Regex.IsMatch(color ?? "", @"^#[0-9a-fA-F]{6}$") ? color : "#FFFFFF";
        var backgroundColor = Regex.IsMatch(slideBackgroundColor ?? "", @"^#[0-9a-fA-F]{6}$") ? slideBackgroundColor : "#111827";
        if (!hasBackgroundImage)
            safeColor = GetReadableTextColor(safeColor, backgroundColor);
        var editorBackground = hasBackgroundImage ? "transparent" : backgroundColor;
        var align = alignment == "Gauche" ? "left" : alignment == "Droite" ? "right" : "center";
        var encodedTarget = WebUtility.UrlEncode(target);
        return $@"<!doctype html><html><head><meta name='viewport' content='width=device-width,initial-scale=1'>
<style>
*{{box-sizing:border-box}}html,body{{margin:0;width:100%;height:100%;overflow:hidden;background:{editorBackground};background-color:{editorBackground};color:{safeColor};font-family:'{safeFont}',Arial,sans-serif}}
.toolbar{{height:27px;display:flex;gap:3px;align-items:center;opacity:.88}}button{{border:1px solid #D8B46A;border-radius:3px;background:#182235;color:white;font-size:11px;padding:2px 6px}}input{{width:23px;height:21px;padding:0;border:0;background:transparent}}
#editor{{height:calc(100% - 29px);min-height:25px;overflow:auto;outline:none;white-space:pre-wrap;overflow-wrap:anywhere;text-align:{align};font-size:{fontSize}px!important;color:{safeColor};font-family:'{safeFont}',Arial,sans-serif;background:transparent!important;background-color:transparent!important;user-select:text;-webkit-user-select:text;cursor:text}}#editor *{{font-size:inherit!important;background:transparent!important;background-color:transparent!important;background-image:none!important}}
</style></head><body><div class='toolbar'>
<button onmousedown='event.preventDefault()' onclick=""fmt('bold')""><b>G</b></button>
<button onmousedown='event.preventDefault()' onclick=""fmt('italic')""><i>I</i></button>
<input aria-label='Couleur' type='color' value='{safeColor}' onmousedown='event.preventDefault()' onchange='colorText(this.value)'>
<button onmousedown='event.preventDefault()' onclick='save()'>✓</button></div>
<div id='editor' contenteditable='true' spellcheck='true'>{html}</div>
<script>
const ed=document.getElementById('editor');let range=null;
function remember(){{let s=getSelection();if(s&&s.rangeCount&&ed.contains(s.anchorNode))range=s.getRangeAt(0).cloneRange();}}
function restore(){{if(!range)return;ed.focus();let s=getSelection();s.removeAllRanges();s.addRange(range);}}
function fmt(cmd){{restore();document.execCommand(cmd,false,null);remember();}}
function colorText(v){{restore();document.execCommand('foreColor',false,v);remember();}}
document.addEventListener('selectionchange',remember);ed.addEventListener('mouseup',remember);ed.addEventListener('keyup',remember);
window.setCanvasStyle=function(size,color,font,align){{ed.style.setProperty('font-size',size+'px','important');ed.style.setProperty('color',color,'important');ed.style.setProperty('font-family',font+', Arial, sans-serif','important');ed.style.setProperty('text-align',align,'important');}};
function save(){{location.href='chustaflorg://canvas?target={encodedTarget}&html='+encodeURIComponent(ed.innerHTML);}}
</script></body></html>";
    }

    private static string GetReadableTextColor(string preferredColor, string backgroundColor)
    {
        static double Luminance(string hex)
        {
            var r = Convert.ToInt32(hex.Substring(1, 2), 16) / 255.0;
            var g = Convert.ToInt32(hex.Substring(3, 2), 16) / 255.0;
            var b = Convert.ToInt32(hex.Substring(5, 2), 16) / 255.0;
            static double Linear(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        }

        var foregroundLuminance = Luminance(preferredColor);
        var backgroundLuminance = Luminance(backgroundColor);
        var contrast = (Math.Max(foregroundLuminance, backgroundLuminance) + 0.05) /
                       (Math.Min(foregroundLuminance, backgroundLuminance) + 0.05);
        if (contrast >= 4.5)
            return preferredColor;

        var blackContrast = (backgroundLuminance + 0.05) / 0.05;
        var whiteContrast = 1.05 / (backgroundLuminance + 0.05);
        return whiteContrast >= blackContrast ? "#FFFFFF" : "#000000";
    }

    private void OnCanvasTextNavigating(object? sender, WebNavigatingEventArgs e)
    {
        const string prefix = "chustaflorg://canvas?";
        if (!e.Url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
        e.Cancel = true;
        try
        {
            var query = e.Url.Substring(prefix.Length).Split('&');
            var target = Uri.UnescapeDataString(query.FirstOrDefault(p => p.StartsWith("target="))?.Substring(7) ?? "");
            var htmlPart = query.FirstOrDefault(p => p.StartsWith("html="))?.Substring(5);
            if (htmlPart is null || SelectedSlide is not Slide slide) return;
            var html = Uri.UnescapeDataString(htmlPart);
            var plain = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ").Trim();
            if (target == "title") { slide.TitleHtmlContent = html; slide.Title = plain; _canvasEditorCache["title"] = html + "|" + slide.TitleFontFamily + "|" + slide.TitleFontSize + "|" + slide.TitleTextColor + "|" + slide.TitleAlignment; }
            else if (target == "body") { slide.BodyHtmlContent = html; slide.Body = plain; _canvasEditorCache["body"] = html + "|" + slide.BodyFontFamily + "|" + slide.BodyFontSize + "|" + slide.BodyTextColor + "|" + slide.BodyAlignment; }
            else if (Guid.TryParse(target, out var id))
            {
                var item = slide.TextElements.FirstOrDefault(t => t.Id == id);
                if (item is null) return;
                item.HtmlContent = html; item.Text = plain; _canvasEditorCache["custom:" + id] = html + "|" + item.FontFamily + "|" + item.FontSize + "|" + item.TextColor + "|" + item.Alignment;
            }
            PreviewTitle.Text = slide.Title; PreviewBody.Text = slide.Body;
            if (_activeSession is not null) _activeSession.NotifyContentChanged();
            ScheduleAutosave();
            SetStatus("Modification du texte enregistrée.");
        }
        catch (Exception ex) { SetStatus("Erreur d'enregistrement du texte : " + ex.Message); }
    }

    private void OnRichTextEditorNavigating(object? sender, WebNavigatingEventArgs e)
    {
        const string prefix = "chustaflorg://update?html=";
        if (!e.Url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
        e.Cancel = true;
        if (_selectedCustomText is null) return;
        var html = Uri.UnescapeDataString(e.Url.Substring(prefix.Length));
        _selectedCustomText.HtmlContent = html;
        _selectedCustomText.Text = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), @"\\s+", " ").Trim();
        UpdatePreview();
        ScheduleAutosave();
        SetStatus("Texte et mise en forme enregistrés.");
    }

    private static FormattedString CreateFormattedText(SlideTextElement item)
    {
        var result = new FormattedString();
        if (string.IsNullOrWhiteSpace(item.HtmlContent))
        {
            result.Spans.Add(new Span { Text = item.Text, FontAttributes = (item.IsBold ? FontAttributes.Bold : FontAttributes.None) | (item.IsItalic ? FontAttributes.Italic : FontAttributes.None), TextColor = Color.FromArgb(item.TextColor) });
            return result;
        }
        var bold = false; var italic = false; var color = item.TextColor;
        foreach (Match token in Regex.Matches(item.HtmlContent, @"<[^>]+>|[^<]+"))
        {
            var value = token.Value;
            if (value.StartsWith("<"))
            {
                var tag = value.ToLowerInvariant();
                if (tag.StartsWith("<b") || tag.StartsWith("<strong")) bold = true;
                if (tag.StartsWith("</b") || tag.StartsWith("</strong")) bold = false;
                if (tag.StartsWith("<i") || tag.StartsWith("<em")) italic = true;
                if (tag.StartsWith("</i") || tag.StartsWith("</em")) italic = false;
                var match = Regex.Match(value, @"(?:color\s*[:=]\s*['""]?|#)(#[0-9a-fA-F]{6})");
                if (match.Success) color = match.Groups[1].Value;
                if (tag.StartsWith("</span") || tag.StartsWith("</font")) color = item.TextColor;
                if (tag.StartsWith("<br") || tag.StartsWith("</div") || tag.StartsWith("</p")) result.Spans.Add(new Span { Text = Environment.NewLine });
            }
            else
            {
                var text = WebUtility.HtmlDecode(value);
                if (text.Length > 0) result.Spans.Add(new Span { Text = text, FontAttributes = (bold ? FontAttributes.Bold : FontAttributes.None) | (italic ? FontAttributes.Italic : FontAttributes.None), TextColor = Color.FromArgb(color) });
            }
        }
        return result;
    }

    private void OnAddTextElementClicked(object? sender, EventArgs e)
    {
        if (SelectedSlide is not Slide slide) return;
        var element = new SlideTextElement { Text = "Nouveau texte", X = 0.25, Y = 0.40 };
        slide.TextElements ??= new List<SlideTextElement>();
        slide.TextElements.Add(element);
        _selectedCustomText = element;
        _selectedTextElement = "Custom";
        _loadingEditor = true;
        RichTextEditorWebView.Source = new HtmlWebViewSource { Html = BuildRichTextEditorHtml(WebUtility.HtmlEncode(element.Text)) };
        TextElementPicker.SelectedItem = "Texte ajouté";
        FontFamilyPicker.SelectedItem = element.FontFamily;
        TextColorEditor.Text = element.TextColor;
        FontSizeSlider.Value = element.FontSize;
        FontSizeValueLabel.Text = $"{element.FontSize:0} pt";
        TextAlignmentPicker.SelectedItem = element.Alignment;
        _loadingEditor = false;
        UpdatePreview();
        SetStatus("Zone de texte ajoutée. Faites-la glisser pour la déplacer.");
        ScheduleAutosave();
    }

    private async void OnDeleteTextElementClicked(object? sender, EventArgs e)
    {
        if (SelectedSlide is not Slide slide) return;
        if (_selectedCustomText is not null)
        {
            slide.TextElements.Remove(_selectedCustomText);
            _selectedCustomText = null;
            _selectedTextElement = "Body";
            _loadingEditor = true;
            RichTextEditorWebView.Source = new HtmlWebViewSource { Html = BuildRichTextEditorHtml(string.Empty) };
            TextElementPicker.SelectedItem = "Contenu";
            LoadSelectedTextStyle(slide);
            _loadingEditor = false;
            UpdatePreview();
            ScheduleAutosave();
            SetStatus("Zone de texte supprimée.");
            return;
        }
        if (_selectedTextElement == "Title" || _selectedTextElement == "Body")
        {
            var title = _selectedTextElement == "Title";
            if (!await DisplayAlert("Supprimer l'élément", title ? "Supprimer le titre de cette diapositive ?" : "Supprimer le contenu de cette diapositive ?", "Supprimer", "Annuler")) return;
            if (title) slide.TitleVisible = false; else slide.BodyVisible = false;
            UpdatePreview();
            ScheduleAutosave();
            SetStatus("Élément supprimé de la diapositive.");
        }
    }

    private void OnTextElementChanged(object? sender, EventArgs e)
    {
        if (SlidesList.SelectedItem is not Slide slide || TextElementPicker.SelectedItem is not string selected)
            return;
        if (selected == "Texte ajouté")
        {
            _selectedCustomText ??= slide.TextElements.LastOrDefault();
            if (_selectedCustomText is null) return;
            _selectedTextElement = "Custom";
        }
        else { _selectedTextElement = selected == "Titre" ? "Title" : "Body"; _selectedCustomText = null; }
        _loadingEditor = true;
        LoadSelectedTextStyle(slide);
        _loadingEditor = false;
        UpdatePreview();
    }

    private void OnTextStyleChanged(object? sender, EventArgs e)
    {
        if (_loadingEditor || SlidesList.SelectedItem is not Slide slide)
            return;

        var font = FontFamilyPicker.SelectedItem?.ToString() ?? "Arial";
        var alignment = TextAlignmentPicker.SelectedItem?.ToString() ?? "Centre";
        var colorText = TextColorEditor.Text?.Trim() ?? string.Empty;
        Color parsedColor;
        try { parsedColor = Color.FromArgb(colorText); }
        catch { return; }

        if (_selectedTextElement == "Custom" && _selectedCustomText is not null)
        {
            _selectedCustomText.FontFamily = font;
            _selectedCustomText.TextColor = colorText;
            _selectedCustomText.Alignment = alignment;
        }
        else if (_selectedTextElement == "Title")
        {
            slide.TitleFontFamily = font;
            slide.TitleTextColor = colorText;
            slide.TitleAlignment = alignment;
        }
        else
        {
            slide.BodyFontFamily = font;
            slide.BodyTextColor = colorText;
            slide.BodyAlignment = alignment;
        }

        UpdatePreview();
        _activeSession?.NotifyContentChanged();
        ScheduleAutosave();
    }

    private void OnFontSizeChanged(object? sender, ValueChangedEventArgs e)
    {
        if (_loadingEditor || SlidesList.SelectedItem is not Slide slide)
            return;

        FontSizeValueLabel.Text = $"{e.NewValue:0} pt";
        if (_selectedTextElement == "Custom" && _selectedCustomText is not null)
            _selectedCustomText.FontSize = e.NewValue;
        else if (_selectedTextElement == "Title")
            slide.TitleFontSize = e.NewValue;
        else
            slide.BodyFontSize = e.NewValue;

        UpdatePreview();
        _activeSession?.NotifyContentChanged();
        ScheduleAutosave();
    }

    private void OnTitleElementTapped(object? sender, TappedEventArgs e)
    {
        _selectedTextElement = "Title";
        if (SlidesList.SelectedItem is Slide slide)
        {
            _loadingEditor = true;
            TextElementPicker.SelectedItem = "Titre";
            LoadSelectedTextStyle(slide);
            _loadingEditor = false;
            UpdatePreview();
        }
    }

    private void OnBodyElementTapped(object? sender, TappedEventArgs e)
    {
        _selectedTextElement = "Body";
        if (SlidesList.SelectedItem is Slide slide)
        {
            _loadingEditor = true;
            TextElementPicker.SelectedItem = "Contenu";
            LoadSelectedTextStyle(slide);
            _loadingEditor = false;
            UpdatePreview();
        }
    }

    private void OnTitlePanUpdated(object? sender, PanUpdatedEventArgs e) =>
        UpdateElementPosition(isTitle: true, e);

    private void OnBodyPanUpdated(object? sender, PanUpdatedEventArgs e) =>
        UpdateElementPosition(isTitle: false, e);

    private void OnTitleResizePanUpdated(object? sender, PanUpdatedEventArgs e) =>
        UpdateElementSize(isTitle: true, e);

    private void OnBodyResizePanUpdated(object? sender, PanUpdatedEventArgs e) =>
        UpdateElementSize(isTitle: false, e);

    private void UpdateElementSize(bool isTitle, PanUpdatedEventArgs e)
    {
        if (SlidesList.SelectedItem is not Slide slide || PreviewCanvas.Width <= 0 || PreviewCanvas.Height <= 0)
            return;

        var element = isTitle ? (View)PreviewTitleBorder : PreviewBodyBorder;
        if (e.StatusType == GestureStatus.Started)
        {
            _resizeStartWidth = isTitle ? slide.TitleWidth : slide.BodyWidth;
            _resizeStartHeight = isTitle ? slide.TitleHeight : slide.BodyHeight;
            _selectedTextElement = isTitle ? "Title" : "Body";
            _loadingEditor = true;
            TextElementPicker.SelectedItem = isTitle ? "Titre" : "Contenu";
            LoadSelectedTextStyle(slide);
            _loadingEditor = false;
            return;
        }

        if (e.StatusType == GestureStatus.Running)
        {
            var width = Math.Clamp(_resizeStartWidth + e.TotalX / PreviewCanvas.Width, 0.15, 0.95);
            var height = Math.Clamp(_resizeStartHeight + e.TotalY / PreviewCanvas.Height, 0.08, 0.85);
            if (isTitle)
            {
                slide.TitleWidth = width;
                slide.TitleHeight = height;
            }
            else
            {
                slide.BodyWidth = width;
                slide.BodyHeight = height;
            }

            var x = isTitle ? slide.TitleX : slide.BodyX;
            var y = isTitle ? slide.TitleY : slide.BodyY;
            AbsoluteLayout.SetLayoutFlags(element, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            AbsoluteLayout.SetLayoutBounds(element, new Rect(x, y, width, height));
        }
        else if (e.StatusType == GestureStatus.Completed)
        {
            ScheduleAutosave();
            SetStatus("Taille de l'élément enregistrée.");
        }
    }

    private void UpdateElementPosition(bool isTitle, PanUpdatedEventArgs e)
    {
        if (SlidesList.SelectedItem is not Slide slide || PreviewCanvas.Width <= 0 || PreviewCanvas.Height <= 0)
            return;

        // Les positions peuvent aller jusqu'à 100 % de la largeur/hauteur :
        // l'élément peut donc dépasser partiellement le bord droit ou inférieur.
        // Les mêmes proportions sont utilisées dans l'écran Multi-Écran.
        const double maxPosition = 0.90;
        var elementWidth = isTitle ? slide.TitleWidth : slide.BodyWidth;
        var elementHeight = isTitle ? slide.TitleHeight : slide.BodyHeight;
        var startX = isTitle ? slide.TitleX : slide.BodyX;
        var startY = isTitle ? slide.TitleY : slide.BodyY;
        var element = isTitle ? (View)PreviewTitleBorder : PreviewBodyBorder;

        if (e.StatusType == GestureStatus.Started)
        {
            _dragStartX = Math.Clamp(startX, 0, maxPosition);
            _dragStartY = Math.Clamp(startY, 0, maxPosition);
            _selectedTextElement = isTitle ? "Title" : "Body";
            _loadingEditor = true;
            TextElementPicker.SelectedItem = isTitle ? "Titre" : "Contenu";
            LoadSelectedTextStyle(slide);
            _loadingEditor = false;
            PreviewTitleBorder.Stroke = isTitle ? Color.FromArgb("#D8B46A") : Colors.Transparent;
            PreviewBodyBorder.Stroke = isTitle ? Colors.Transparent : Color.FromArgb("#D8B46A");
            return;
        }

        if (e.StatusType == GestureStatus.Running)
        {
            var newX = Math.Clamp(_dragStartX + e.TotalX / PreviewCanvas.Width, 0, maxPosition);
            var newY = Math.Clamp(_dragStartY + e.TotalY / PreviewCanvas.Height, 0, maxPosition);
            if (isTitle)
            {
                slide.TitleX = newX;
                slide.TitleY = newY;
            }
            else
            {
                slide.BodyX = newX;
                slide.BodyY = newY;
            }

            // Évite de reconstruire tout l'aperçu pendant le geste : cela peut
            // interrompre ou limiter le déplacement sur Windows.
            AbsoluteLayout.SetLayoutFlags(element, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            AbsoluteLayout.SetLayoutBounds(element, new Rect(newX, newY, elementWidth, elementHeight));
        }
        else if (e.StatusType == GestureStatus.Completed)
        {
            ScheduleAutosave();
            SetStatus("Position de l'élément enregistrée.");
        }
    }

    private static TextAlignment GetTextAlignment(string? alignment) => alignment switch
    {
        "Gauche" => TextAlignment.Start,
        "Droite" => TextAlignment.End,
        _ => TextAlignment.Center
    };

    private void OnTitleCanvasEditorNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success || SelectedSlide is not Slide slide) return;
        _canvasEditorsReady.Add(PreviewTitleEditor);
        ApplyCanvasEditorStyle(PreviewTitleEditor, slide.TitleFontFamily, slide.TitleFontSize, slide.TitleTextColor, slide.TitleAlignment, slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath));
    }

    private void OnBodyCanvasEditorNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success || SelectedSlide is not Slide slide) return;
        _canvasEditorsReady.Add(PreviewBodyEditor);
        ApplyCanvasEditorStyle(PreviewBodyEditor, slide.BodyFontFamily, slide.BodyFontSize, slide.BodyTextColor, slide.BodyAlignment, slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath));
    }

    private async void ApplyCanvasEditorStyle(WebView editor, string fontFamily, double fontSize, string textColor, string alignment, string backgroundColor, bool hasBackgroundImage)
    {
        // Ne jamais envoyer de JavaScript avant que la page de cet éditeur soit réellement chargée.
        if (!_canvasEditorsReady.Contains(editor)) return;
        try
        {
            var safeColor = Regex.IsMatch(textColor ?? "", @"^#[0-9a-fA-F]{6}$") ? textColor : "#FFFFFF";
            var safeBackground = Regex.IsMatch(backgroundColor ?? "", @"^#[0-9a-fA-F]{6}$") ? backgroundColor : "#111827";
            if (!hasBackgroundImage) safeColor = GetReadableTextColor(safeColor, safeBackground);
            var align = alignment == "Gauche" ? "left" : alignment == "Droite" ? "right" : "center";
            var script = "window.setCanvasStyle && window.setCanvasStyle(" + JsonSerializer.Serialize(fontSize) + "," + JsonSerializer.Serialize(safeColor) + "," + JsonSerializer.Serialize(fontFamily) + "," + JsonSerializer.Serialize(align) + ");";
            await editor.EvaluateJavaScriptAsync(script);
        }
        catch { }
    }
    private void UpdatePreview()
    {
        // Le changement de diapositive recharge le contenu des éditeurs intégrés.
        var currentSlideId = SelectedSlide?.Id.ToString() ?? string.Empty;
        if (_canvasEditorCache.TryGetValue("__slide", out var previousSlide) && previousSlide != currentSlideId)
        { _canvasEditorCache.Remove("title"); _canvasEditorCache.Remove("body"); }
        _canvasEditorCache["__slide"] = currentSlideId;
        if (_slides.Count == 0)
        {
            PreviewTitle.Text = "Aucune diapositive";
            PreviewBody.Text = "Ajoutez une diapositive pour commencer.";
            return;
        }

        var slide = SlidesList.SelectedItem as Slide ?? _slides[Math.Clamp(_selectedIndex, 0, _slides.Count - 1)];
        PreviewTitleBorder.IsVisible = slide.TitleVisible;
        PreviewBodyBorder.IsVisible = slide.BodyVisible;
        PreviewTitle.Text = slide.Title;
        ApplyNativeWebViewBackground(PreviewTitleEditor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath) ? Colors.Transparent : Color.FromArgb(slide.BackgroundColor));
        var titleHtml = slide.TitleHtmlContent ?? WebUtility.HtmlEncode(slide.Title);
        var titleSignature = titleHtml + "|" + slide.BackgroundColor + "|" + slide.BackgroundPath;
        if (!_canvasEditorCache.TryGetValue("title", out var cachedTitle) || cachedTitle != titleSignature)
        {
            _canvasEditorsReady.Remove(PreviewTitleEditor);
            PreviewTitleEditor.Source = new HtmlWebViewSource { Html = BuildCanvasEditorHtml(titleHtml, slide.TitleFontFamily, slide.TitleFontSize, slide.TitleTextColor, slide.TitleAlignment, "title", slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath)) };
            _canvasEditorCache["title"] = titleSignature;
        }
        ApplyCanvasEditorStyle(PreviewTitleEditor, slide.TitleFontFamily, slide.TitleFontSize, slide.TitleTextColor, slide.TitleAlignment, slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath));
        PreviewTitle.FontFamily = slide.TitleFontFamily;
        PreviewTitle.FontSize = slide.TitleFontSize;
        PreviewTitle.TextColor = Color.FromArgb(slide.TitleTextColor);
        PreviewTitle.HorizontalTextAlignment = GetTextAlignment(slide.TitleAlignment);

        PreviewBody.Text = slide.Body;
        ApplyNativeWebViewBackground(PreviewBodyEditor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath) ? Colors.Transparent : Color.FromArgb(slide.BackgroundColor));
        var bodyHtml = slide.BodyHtmlContent ?? WebUtility.HtmlEncode(slide.Body);
        var bodySignature = bodyHtml + "|" + slide.BackgroundColor + "|" + slide.BackgroundPath;
        if (!_canvasEditorCache.TryGetValue("body", out var cachedBody) || cachedBody != bodySignature)
        {
            _canvasEditorsReady.Remove(PreviewBodyEditor);
            PreviewBodyEditor.Source = new HtmlWebViewSource { Html = BuildCanvasEditorHtml(bodyHtml, slide.BodyFontFamily, slide.BodyFontSize, slide.BodyTextColor, slide.BodyAlignment, "body", slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath)) };
            _canvasEditorCache["body"] = bodySignature;
        }
        ApplyCanvasEditorStyle(PreviewBodyEditor, slide.BodyFontFamily, slide.BodyFontSize, slide.BodyTextColor, slide.BodyAlignment, slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath));
        PreviewBody.FontFamily = slide.BodyFontFamily;
        PreviewBody.FontSize = slide.BodyFontSize;
        PreviewBody.TextColor = Color.FromArgb(slide.BodyTextColor);
        PreviewBody.HorizontalTextAlignment = GetTextAlignment(slide.BodyAlignment);

        // Géométrie normalisée identique à celle de l'écran public Multi-Écran.
        AbsoluteLayout.SetLayoutFlags(PreviewTitleBorder, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
        AbsoluteLayout.SetLayoutFlags(PreviewBodyBorder, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
        AbsoluteLayout.SetLayoutBounds(PreviewTitleBorder, new Rect(slide.TitleX, slide.TitleY, slide.TitleWidth, slide.TitleHeight));
        AbsoluteLayout.SetLayoutBounds(PreviewBodyBorder, new Rect(slide.BodyX, slide.BodyY, slide.BodyWidth, slide.BodyHeight));
        RenderCustomTextElements(slide);
        PreviewTitleBorder.Stroke = _selectedTextElement == "Title" ? Color.FromArgb("#D8B46A") : Colors.Transparent;
        PreviewBodyBorder.Stroke = _selectedTextElement == "Body" ? Color.FromArgb("#D8B46A") : Colors.Transparent;

        PreviewBackground.Source = !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath) ? ImageSource.FromFile(slide.BackgroundPath) : null;
        PreviewBackground.IsVisible = PreviewBackground.Source is not null;
        PreviewPanel.BackgroundColor = Color.FromArgb(slide.BackgroundColor);
    }

    private void RenderCustomTextElements(Slide slide)
    {
        foreach (var stale in _customTextViews.Keys.Where(id => slide.TextElements.All(item => item.Id != id)).ToList())
        {
            PreviewCanvas.Children.Remove(_customTextViews[stale]);
            _customTextViews.Remove(stale);
            _customCanvasEditors.Remove(stale);
            _canvasEditorCache.Remove("custom:" + stale);
        }
        slide.TextElements ??= new List<SlideTextElement>();
        foreach (var item in slide.TextElements)
        {
            if (!_customTextViews.TryGetValue(item.Id, out var border))
            {
                var editor = new WebView { BackgroundColor = Colors.Transparent };
                editor.Navigating += OnCanvasTextNavigating;
                editor.Navigated += (_, _) =>
                {
                    if (SelectedSlide is not Slide currentSlide) return;
                    var currentItem = currentSlide.TextElements.FirstOrDefault(x => x.Id == item.Id);
                    if (currentItem is null) return;
                    _canvasEditorsReady.Add(editor);
                    ApplyCanvasEditorStyle(editor, currentItem.FontFamily, currentItem.FontSize, currentItem.TextColor, currentItem.Alignment, currentSlide.BackgroundColor, !string.IsNullOrWhiteSpace(currentSlide.BackgroundPath) && File.Exists(currentSlide.BackgroundPath));
                };
                _customCanvasEditors[item.Id] = editor;
                var move = new Border { WidthRequest = 24, HeightRequest = 22, BackgroundColor = Color.FromArgb("#263246"), Stroke = Color.FromArgb("#D8B46A"), StrokeThickness = 1, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 4 }, HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.Start, ZIndex = 6, Content = new Label { Text = "✥", TextColor = Colors.White, FontSize = 13, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center, InputTransparent = true } };
                var resize = new Border { WidthRequest = 22, HeightRequest = 22, BackgroundColor = Color.FromArgb("#D8B46A"), Stroke = Color.FromArgb("#111827"), StrokeThickness = 1, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 4 }, HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.End, ZIndex = 5, Content = new Label { Text = "↘", TextColor = Color.FromArgb("#111827"), FontSize = 15, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center, InputTransparent = true } };
                var inner = new Grid(); inner.Children.Add(editor); inner.Children.Add(move); inner.Children.Add(resize);
                border = new Border { BackgroundColor = Colors.Transparent, Stroke = Color.FromArgb("#D8B46A"), StrokeThickness = 2, Padding = 8, Content = inner };
                var pan = new PanGestureRecognizer(); pan.PanUpdated += (_, e) => UpdateCustomElementPosition(item, border, e); move.GestureRecognizers.Add(pan);
                var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => SelectCustomTextElement(slide, item); move.GestureRecognizers.Add(tap);
                var resizePan = new PanGestureRecognizer(); resizePan.PanUpdated += (_, e) => UpdateCustomElementSize(item, border, e); resize.GestureRecognizers.Add(resizePan);
                PreviewCanvas.Children.Add(border); _customTextViews[item.Id] = border;
            }
            if (_customCanvasEditors.TryGetValue(item.Id, out var canvasEditor))
            {
                ApplyNativeWebViewBackground(canvasEditor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath) ? Colors.Transparent : Color.FromArgb(slide.BackgroundColor));
                var key = "custom:" + item.Id;
                var html = item.HtmlContent ?? WebUtility.HtmlEncode(item.Text);
                var signature = html + "|" + slide.BackgroundColor + "|" + slide.BackgroundPath;
                if (!_canvasEditorCache.TryGetValue(key, out var cached) || cached != signature)
                {
                    _canvasEditorsReady.Remove(canvasEditor);
                    canvasEditor.Source = new HtmlWebViewSource { Html = BuildCanvasEditorHtml(html, item.FontFamily, item.FontSize, item.TextColor, item.Alignment, item.Id.ToString(), slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath)) };
                    _canvasEditorCache[key] = signature;
                }
                ApplyCanvasEditorStyle(canvasEditor, item.FontFamily, item.FontSize, item.TextColor, item.Alignment, slide.BackgroundColor, !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath));
            }
            border.Stroke = _selectedCustomText?.Id == item.Id ? Color.FromArgb("#FBBF24") : Color.FromArgb("#D8B46A");
            AbsoluteLayout.SetLayoutFlags(border, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            AbsoluteLayout.SetLayoutBounds(border, new Rect(item.X, item.Y, item.Width, item.Height));
        }
    }

    private void SelectCustomTextElement(Slide slide, SlideTextElement item)
    {
        _selectedCustomText = item; _selectedTextElement = "Custom";
        _loadingEditor = true;
        TextElementPicker.SelectedItem = "Texte ajouté"; RichTextEditorWebView.Source = new HtmlWebViewSource { Html = BuildRichTextEditorHtml(item.HtmlContent ?? WebUtility.HtmlEncode(item.Text)) };
        LoadSelectedTextStyle(slide); _loadingEditor = false; UpdatePreview();
    }

    private void UpdateCustomElementPosition(SlideTextElement item, View view, PanUpdatedEventArgs e)
    {
        if (PreviewCanvas.Width <= 0 || PreviewCanvas.Height <= 0) return;
        if (e.StatusType == GestureStatus.Started) { _customDragStartX[item.Id] = item.X; _customDragStartY[item.Id] = item.Y; SelectCustomTextElement(SelectedSlide!, item); }
        else if (e.StatusType == GestureStatus.Running)
        {
            item.X = Math.Clamp(_customDragStartX[item.Id] + e.TotalX / PreviewCanvas.Width, 0, 0.90);
            item.Y = Math.Clamp(_customDragStartY[item.Id] + e.TotalY / PreviewCanvas.Height, 0, 0.90);
            AbsoluteLayout.SetLayoutBounds(view, new Rect(item.X, item.Y, item.Width, item.Height));
        }
        else if (e.StatusType == GestureStatus.Completed) ScheduleAutosave();
    }

    private void UpdateCustomElementSize(SlideTextElement item, View view, PanUpdatedEventArgs e)
    {
        if (PreviewCanvas.Width <= 0 || PreviewCanvas.Height <= 0) return;
        if (e.StatusType == GestureStatus.Started) { _customResizeStartWidth[item.Id] = item.Width; _customResizeStartHeight[item.Id] = item.Height; if (SelectedSlide is Slide slide) SelectCustomTextElement(slide, item); }
        else if (e.StatusType == GestureStatus.Running)
        {
            item.Width = Math.Clamp(_customResizeStartWidth[item.Id] + e.TotalX / PreviewCanvas.Width, 0.15, 0.95);
            item.Height = Math.Clamp(_customResizeStartHeight[item.Id] + e.TotalY / PreviewCanvas.Height, 0.08, 0.85);
            AbsoluteLayout.SetLayoutBounds(view, new Rect(item.X, item.Y, item.Width, item.Height));
        }
        else if (e.StatusType == GestureStatus.Completed) ScheduleAutosave();
    }

    private void OnAddSlideClicked(object? sender, EventArgs e)
    {
        var slide = new Slide
        {
            Title = $"Diapositive {_slides.Count + 1}",
            Body = "Saisissez votre texte ici"
        };
        _slides.Add(slide);
        SlidesList.SelectedItem = slide;
        SetStatus("Diapositive ajoutée");
        ScheduleAutosave();
    }

    private async void OnDeleteSlideClicked(object? sender, EventArgs e)
    {
        if (SlidesList.SelectedItem is not Slide slide)
            return;

        var confirmed = await DisplayAlert("Supprimer", "Supprimer cette diapositive ?", "Supprimer", "Annuler");
        if (!confirmed)
            return;

        var index = _slides.IndexOf(slide);
        _slides.Remove(slide);
        if (_slides.Count == 0)
            OnAddSlideClicked(this, EventArgs.Empty);
        else
            SlidesList.SelectedItem = _slides[Math.Clamp(index, 0, _slides.Count - 1)];

        SetStatus("Diapositive supprimée");
        ScheduleAutosave();
    }

    private void OnPreviousClicked(object? sender, EventArgs e) => SelectSlide(_selectedIndex - 1);
    private void OnNextClicked(object? sender, EventArgs e) => SelectSlide(_selectedIndex + 1);

    private void SelectSlide(int index)
    {
        if (_slides.Count == 0)
            return;

        var bounded = Math.Clamp(index, 0, _slides.Count - 1);
        SlidesList.SelectedItem = _slides[bounded];
        _selectedIndex = bounded;
        _activeSession?.GoTo(bounded);
        UpdatePreview();
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        try
        {
            var name = await DisplayPromptAsync("Enregistrer le projet", "Nom du projet", initialValue: _project.Name);
            if (string.IsNullOrWhiteSpace(name))
                return;

            _project.Name = name.Trim();
            _project.Slides = _slides.ToList();
            var safeName = string.Concat(_project.Name.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(FileSystem.AppDataDirectory, safeName + ".chustaflorg");
            await _projectService.SaveAsync(_project, path);
            SetStatus("Enregistré localement · " + Path.GetFileName(path));
            ScheduleAutosave();
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Save project", ex);
            SetStatus("Erreur d'enregistrement : " + ex.Message);
        }
    }

    private async void OnOpenClicked(object? sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Ouvrir un projet ChustaFlorg",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.WinUI] = new[] { ".chustaflorg", ".json" },
                    [DevicePlatform.Android] = new[] { "application/json", "application/octet-stream" },
                    [DevicePlatform.iOS] = new[] { "public.json", "public.data" },
                    [DevicePlatform.MacCatalyst] = new[] { "public.json", "public.data" }
                })
            });

            if (file is null)
                return;

            await using var stream = await file.OpenReadAsync();
            _project = await _projectService.LoadAsync(stream);
            _slides.Clear();
            foreach (var slide in _project.Slides)
                _slides.Add(slide);

            if (_slides.Count == 0)
                _slides.Add(new Slide());

            SlidesList.SelectedItem = _slides[0];
            _selectedIndex = 0;
            SetStatus("Projet ouvert · " + file.FileName);
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Open project", ex);
            SetStatus("Impossible d'ouvrir : " + ex.Message);
        }
    }



    private async Task<string> CopyPickedFileToCacheAsync(FileResult file, string prefix)
    {
        var destination = Path.Combine(FileSystem.CacheDirectory, $"{prefix}-{Guid.NewGuid():N}{Path.GetExtension(file.FileName)}");
        await using var source = await file.OpenReadAsync();
        await using var target = File.Create(destination);
        await source.CopyToAsync(target);
        return destination;
    }

    private async void OnImportPresentationClicked(object? sender, EventArgs e)
    {
        string? temporaryPath = null;
        string? safetyPath = null;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Importer une présentation ChustaFlorg" });
            if (file is null) return;

            var confirmed = await DisplayAlert("Importer une présentation",
                "La présentation actuellement ouverte sera remplacée. Une sauvegarde de sécurité sera créée avant l'importation.",
                "Continuer", "Annuler");
            if (!confirmed) return;

            _project.Slides = _slides.ToList();
            safetyPath = Path.Combine(FileSystem.CacheDirectory, $"import-safety-{Guid.NewGuid():N}.chustaflorg");
            await _projectService.SaveAsync(_project, safetyPath);
            await _reliabilityService.CreateBackupAsync(safetyPath);

            temporaryPath = await CopyPickedFileToCacheAsync(file, "presentation-import");
            PresentationProject imported;
            if (Path.GetExtension(file.FileName).Equals(".chustaflorgpkg", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(file.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var importRoot = Path.Combine(FileSystem.AppDataDirectory, "ImportedProjects", Guid.NewGuid().ToString("N"));
                imported = await _transferService.ImportPresentationAsync(temporaryPath, importRoot);
            }
            else
            {
                await using var stream = File.OpenRead(temporaryPath);
                imported = await _projectService.LoadAsync(stream);
            }

            _project = imported;
            _slides.Clear();
            foreach (var slide in _project.Slides) _slides.Add(slide);
            if (_slides.Count == 0) _slides.Add(new Slide());
            _selectedIndex = 0;
            _activeSession = null;
            SlidesList.SelectedItem = _slides[0];
            UpdatePreview();
            ScheduleAutosave();
            TransferStatusLabel.Text = $"Présentation importée : {_slides.Count} diapositive(s).";
            SetStatus("Présentation importée avec succès.");
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Import presentation", ex);
            TransferStatusLabel.Text = "Importation impossible : " + ex.Message;
        }
        finally
        {
            try { if (temporaryPath is not null && File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
            try { if (safetyPath is not null && File.Exists(safetyPath)) File.Delete(safetyPath); } catch { }
        }
    }

    private async Task<string?> SaveExportToComputerAsync(string sourcePath, string suggestedFileName, string fileTypeName, string extension)
    {
#if WINDOWS
        var mauiWindow = Application.Current?.Windows.FirstOrDefault();
        if (mauiWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
            throw new InvalidOperationException("La fenêtre Windows active est introuvable.");

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName)
        };
        picker.FileTypeChoices.Add(fileTypeName, new List<string> { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow));

        var destinationFile = await picker.PickSaveFileAsync();
        if (destinationFile is null)
            return null;

        await using var source = File.OpenRead(sourcePath);
        await using var destination = await destinationFile.OpenStreamForWriteAsync();
        destination.SetLength(0);
        await source.CopyToAsync(destination);
        return destinationFile.Path;
#else
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = "Exporter " + fileTypeName,
            File = new ShareFile(sourcePath)
        });
        return sourcePath;
#endif
    }

    private async void OnExportPresentationClicked(object? sender, EventArgs e)
    {
        var destination = Path.Combine(FileSystem.CacheDirectory, $"ChustaFlorg-{DateTime.Now:yyyyMMdd-HHmmss}.chustaflorgpkg");
        try
        {
            _project.Slides = _slides.ToList();
            var mediaCount = await _transferService.ExportPresentationAsync(_project, MediaDirectory, destination);
            var savedPath = await SaveExportToComputerAsync(
                destination,
                Path.GetFileName(destination),
                "Présentation ChustaFlorg",
                ".chustaflorgpkg");
            if (savedPath is null)
            {
                TransferStatusLabel.Text = "Exportation annulée.";
                return;
            }
#if WINDOWS
            TransferStatusLabel.Text = $"Présentation enregistrée : {_slides.Count} diapositive(s), {mediaCount} média(s).";
            SetStatus("Présentation enregistrée sur l'ordinateur : " + savedPath);
#else
            TransferStatusLabel.Text = $"Export préparé : {_slides.Count} diapositive(s), {mediaCount} média(s) associé(s).";
            SetStatus("Présentation prête à être partagée ou enregistrée.");
#endif
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Export presentation", ex);
            TransferStatusLabel.Text = "Exportation impossible : " + ex.Message;
        }
    }

    private async void OnImportMediaLibraryClicked(object? sender, EventArgs e)
    {
        string? temporaryPath = null;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Importer une médiathèque ChustaFlorg" });
            if (file is null) return;
            temporaryPath = await CopyPickedFileToCacheAsync(file, "media-library-import");
            var imported = await _transferService.ImportMediaLibraryAsync(temporaryPath, MediaDirectory);
            LoadMediaLibrary();
            MediaAssetsView.ItemsSource = _mediaAssets;
            TransferStatusLabel.Text = $"{imported} fichier(s) ajouté(s) à la médiathèque.";
            SetStatus("Médiathèque importée avec succès.");
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Import media library", ex);
            TransferStatusLabel.Text = "Importation de la médiathèque impossible : " + ex.Message;
        }
        finally
        {
            try { if (temporaryPath is not null && File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }
    }

    private async void OnExportMediaLibraryClicked(object? sender, EventArgs e)
    {
        var destination = Path.Combine(FileSystem.CacheDirectory, $"ChustaFlorg-MediaLibrary-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        try
        {
            var count = await _transferService.ExportMediaLibraryAsync(MediaDirectory, destination);
            var savedPath = await SaveExportToComputerAsync(
                destination,
                Path.GetFileName(destination),
                "Médiathèque ChustaFlorg",
                ".zip");
            if (savedPath is null)
            {
                TransferStatusLabel.Text = "Exportation de la médiathèque annulée.";
                return;
            }
#if WINDOWS
            TransferStatusLabel.Text = $"Médiathèque enregistrée : {count} fichier(s).";
            SetStatus("Médiathèque enregistrée sur l'ordinateur : " + savedPath);
#else
            TransferStatusLabel.Text = $"Export de la médiathèque prêt : {count} fichier(s).";
            SetStatus("Médiathèque prête à être partagée ou enregistrée.");
#endif
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Export media library", ex);
            TransferStatusLabel.Text = "Exportation de la médiathèque impossible : " + ex.Message;
        }
    }

    private void ShowRightPanel(string panel)
    {
        InspectorPanel.IsVisible = panel == "Properties";
        MediaPanel.IsVisible = panel == "Media";
        ApplicationThemePanel.IsVisible = panel == "ApplicationTheme";
        LyricsPanel.IsVisible = panel == "Lyrics";
        BiblePanel.IsVisible = panel == "Bible";
        RemotePanel.IsVisible = panel == "Remote";
        ReliabilityPanel.IsVisible = panel == "Reliability";
        ImportExportPanel.IsVisible = panel == "ImportExport";
    }

    private void OnToolPropertiesClicked(object? sender, EventArgs e) => ShowRightPanel("Properties");
    private void OnToolMediaClicked(object? sender, EventArgs e) => ShowRightPanel("Media");
    private void OnToolApplicationThemeClicked(object? sender, EventArgs e) => ShowRightPanel("ApplicationTheme");
    private void OnToolLyricsClicked(object? sender, EventArgs e) => ShowRightPanel("Lyrics");
    private void OnToolBibleClicked(object? sender, EventArgs e) => ShowRightPanel("Bible");
    private void OnToolRemoteClicked(object? sender, EventArgs e) => ShowRightPanel("Remote");
    private async void OnToolReliabilityClicked(object? sender, EventArgs e)
    {
        ShowRightPanel("Reliability");
        await RunDiagnosticsAsync();
    }
    private void OnToolImportExportClicked(object? sender, EventArgs e) => ShowRightPanel("ImportExport");

    private Slide? SelectedSlide => SlidesList.SelectedItem as Slide;

    private void OnApplicationThemeChanged(object? sender, EventArgs e)
    {
        if (ApplicationThemePicker.SelectedItem is string themeName)
            ApplyApplicationTheme(themeName);
    }

    private void ApplyApplicationTheme(string themeName)
    {
        ApplicationThemeService.Apply(this, themeName);
        if (BibleContentHost.Content is BiblePage biblePage)
            biblePage.ApplyApplicationTheme(themeName);
        if (WorshipContentHost.Content is WorshipPage worshipPage)
            worshipPage.ApplyApplicationTheme(themeName);
        ApplicationThemeStatusLabel.Text = "Thème actif : " + themeName;
        SetStatus("Apparence de l'application mise à jour : " + themeName + ".");
    }

    private string MediaDirectory => System.IO.Path.Combine(FileSystem.AppDataDirectory, "MediaLibrary");

    private void LoadMediaLibrary()
    {
        Directory.CreateDirectory(MediaDirectory);
        _mediaAssets.Clear();
        foreach (var path in Directory.EnumerateFiles(MediaDirectory).OrderBy(p => System.IO.Path.GetFileName(p)))
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            var kind = ext is ".mp4" or ".mov" or ".avi" or ".mkv" or ".wmv" or ".webm" ? "Video" : ext is ".mp3" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".flac" or ".wma" ? "Audio" : "Image";
            _mediaAssets.Add(new MediaLibraryItem { Name = System.IO.Path.GetFileName(path), Path = path, Kind = kind });
        }
    }

    private void OnMediaSearchChanged(object? sender, TextChangedEventArgs e)
    {
        var query = e.NewTextValue?.Trim() ?? string.Empty;
        MediaAssetsView.ItemsSource = string.IsNullOrEmpty(query) ? _mediaAssets :
            _mediaAssets.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void OnMediaAssetSelected(object? sender, SelectionChangedEventArgs e)
    {
        _selectedMedia = e.CurrentSelection.FirstOrDefault() as MediaLibraryItem;
        MediaStatusLabel.Text = _selectedMedia is null ? "Aucun média sélectionné" : $"{_selectedMedia.Kind} · {_selectedMedia.Name}";
    }

    private async Task ImportMediaAsync(string kind)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = $"Importer {kind.ToLowerInvariant()}" });
            if (file is null) return;
            Directory.CreateDirectory(MediaDirectory);
            var destination = System.IO.Path.Combine(MediaDirectory, $"{Guid.NewGuid():N}_{System.IO.Path.GetFileName(file.FileName)}");
            await using (var source = await file.OpenReadAsync())
            await using (var target = File.Create(destination))
                await source.CopyToAsync(target);
            LoadMediaLibrary();
            _selectedMedia = _mediaAssets.FirstOrDefault(item => item.Path == destination);
            MediaAssetsView.SelectedItem = _selectedMedia;
            MediaStatusLabel.Text = $"{kind} importé : {file.FileName}";
            SetStatus("Média ajouté à la médiathèque locale.");
        }
        catch (Exception ex) { SetStatus("Importation impossible : " + ex.Message); }
    }

    private async void OnImportImageClicked(object? sender, EventArgs e) => await ImportMediaAsync("Image");
    private async void OnImportVideoClicked(object? sender, EventArgs e) => await ImportMediaAsync("Vidéo");
    private async void OnImportAudioClicked(object? sender, EventArgs e) => await ImportMediaAsync("Audio");

    private void OnInsertMediaClicked(object? sender, EventArgs e)
    {
        if (_selectedMedia is null || SelectedSlide is not Slide slide) { SetStatus("Sélectionnez un média et une diapositive."); return; }
        if (_selectedMedia.Kind == "Image")
        {
            slide.BackgroundPath = _selectedMedia.Path;
            SetStatus("Image associée à la diapositive sélectionnée.");
        }
        else SetStatus("Vidéo conservée dans la médiathèque. Le lecteur vidéo Live reste à intégrer.");
        ScheduleAutosave();
    }

    private void OnSetMediaBackgroundClicked(object? sender, EventArgs e)
    {
        if (_selectedMedia is null || _selectedMedia.Kind != "Image" || SelectedSlide is not Slide slide)
        {
            SetStatus("Sélectionnez une image et une diapositive pour définir l'arrière-plan.");
            return;
        }

        slide.BackgroundPath = _selectedMedia.Path;
        UpdatePreview();
        SetStatus("Arrière-plan image appliqué à la diapositive.");
        ScheduleAutosave();
    }

    private void OnSetSlideAudioClicked(object? sender, EventArgs e)
    {
        if (_selectedMedia is null || _selectedMedia.Kind != "Audio" || SelectedSlide is not Slide slide)
        {
            SetStatus("Sélectionnez un fichier audio et une diapositive.");
            return;
        }

        slide.BackgroundAudioPath = _selectedMedia.Path;
        SetStatus("Piste audio associée à la diapositive. Elle est conservée avec le projet local.");
        ScheduleAutosave();
    }

    private async void OnOpenMediaClicked(object? sender, EventArgs e)
    {
        if (_selectedMedia is null || !File.Exists(_selectedMedia.Path))
        {
            SetStatus("Sélectionnez un média existant.");
            return;
        }

        try
        {
            await Launcher.Default.OpenAsync(new OpenFileRequest("Ouvrir le média", new ReadOnlyFile(_selectedMedia.Path)));
        }
        catch (Exception ex)
        {
            SetStatus("Ouverture du média impossible : " + ex.Message);
        }
    }

    private void ApplyMediaBackgroundColor(string color)
    {
        if (SelectedSlide is not Slide slide)
        {
            SetStatus("Sélectionnez une diapositive.");
            return;
        }

        slide.BackgroundColor = color;
        slide.BackgroundPath = null;
        UpdatePreview();
        SetStatus("Couleur d'arrière-plan appliquée.");
        ScheduleAutosave();
    }

    private void OnMediaBackgroundNightClicked(object? sender, EventArgs e) => ApplyMediaBackgroundColor("#111827");
    private void OnMediaBackgroundBurgundyClicked(object? sender, EventArgs e) => ApplyMediaBackgroundColor("#5B1D35");
    private void OnMediaBackgroundForestClicked(object? sender, EventArgs e) => ApplyMediaBackgroundColor("#164E3B");
    private void OnMediaBackgroundLightClicked(object? sender, EventArgs e) => ApplyMediaBackgroundColor("#F1F5F9");

    private void OnApplyTransitionClicked(object? sender, EventArgs e)
    {
        if (SelectedSlide is not Slide slide)
        {
            SetStatus("Sélectionnez une diapositive.");
            return;
        }

        slide.Transition = TransitionPicker.SelectedItem?.ToString() ?? "Fondu";
        SetStatus("Transition enregistrée : " + slide.Transition);
        ScheduleAutosave();
    }

    private void OnDeleteMediaClicked(object? sender, EventArgs e)
    {
        if (_selectedMedia is null) return;
        try
        {
            if (File.Exists(_selectedMedia.Path)) File.Delete(_selectedMedia.Path);
            _mediaAssets.Remove(_selectedMedia);
            _selectedMedia = null;
            MediaAssetsView.SelectedItem = null;
            MediaStatusLabel.Text = "Média supprimé de la médiathèque.";
        }
        catch (Exception ex) { SetStatus("Suppression impossible : " + ex.Message); }
    }

    private void AddSlidesToPlaylist(IReadOnlyList<Slide> slides)
    {
        foreach (var slide in slides) _slides.Add(slide);
        if (slides.Count > 0)
        {
            SlidesList.SelectedItem = slides[0];
            _selectedIndex = _slides.IndexOf(slides[0]);
            UpdatePreview();
        }
        SetStatus($"{slides.Count} diapositive(s) ajoutée(s) à la présentation.");
        ScheduleAutosave();
    }

    private void OnBibleClicked(object? sender, EventArgs e) => ShowRightPanel("Bible");

    private void OnWorshipClicked(object? sender, EventArgs e) => ShowRightPanel("Lyrics");

    private async void OnLiveClicked(object? sender, EventArgs e)
    {
        if (_slides.Count == 0)
        {
            SetStatus("Ajoutez une diapositive avant de démarrer.");
            return;
        }

        var session = _activeSession ?? new LiveProductionSession(_slides.ToList(), _selectedIndex);
        _activeSession = session;
#if WINDOWS
        var app = Application.Current;
        if (app is null)
        {
            SetStatus("Impossible d'ouvrir les écrans.");
            return;
        }

        app.OpenWindow(new Window(new LivePage(session, LiveScreenRole.Public))
        {
            Title = "ChustaFlorg · Écran public"
        });
        app.OpenWindow(new Window(new LivePage(session, LiveScreenRole.Operator))
        {
            Title = "ChustaFlorg · Écran opérateur"
        });
        app.OpenWindow(new Window(new LivePage(session, LiveScreenRole.Stage))
        {
            Title = "ChustaFlorg · Écran de scène"
        });
        SetStatus("Production lancée : 3 fenêtres synchronisées. Déplacez chaque fenêtre sur l'écran souhaité.");
#else
        await Navigation.PushModalAsync(new NavigationPage(new LivePage(session, LiveScreenRole.Operator)));
        SetStatus("Présentation ouverte. Le mode multi-fenêtres dépend de la plateforme.");
#endif
    }

    private void ScheduleAutosave()
    {
        _autosaveCts?.Cancel();
        _autosaveCts?.Dispose();
        var cancellation = new CancellationTokenSource();
        _autosaveCts = cancellation;
        _ = SaveAfterDelayAsync(cancellation);
    }

    private async Task SaveAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(900, cancellation.Token);
            _project.Slides = _slides.ToList();
            var path = _reliabilityService.AutosavePath;
            if (File.Exists(path))
                await _reliabilityService.CreateBackupAsync(path, cancellation.Token);
            await _projectService.SaveAsync(_project, path, cancellation.Token);
            SetStatus("Sauvegarde automatique effectuée");
        }
        catch (OperationCanceledException)
        {
            // A newer edit has scheduled the next autosave.
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Autosave", ex);
            SetStatus("Sauvegarde automatique impossible : " + ex.Message);
        }
    }

    private async void OnCreateBackupClicked(object? sender, EventArgs e)
    {
        var temporaryPath = Path.Combine(_reliabilityService.RootDirectory, "manual-backup-source.chustaflorg");
        try
        {
            _project.Slides = _slides.ToList();
            await _projectService.SaveAsync(_project, temporaryPath);
            await _reliabilityService.CreateBackupAsync(temporaryPath);
            BackupStatusLabel.Text = $"Sauvegarde créée. {_reliabilityService.GetBackupCount()} copie(s) conservée(s).";
            SetStatus("Sauvegarde manuelle créée.");
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Manual backup", ex);
            BackupStatusLabel.Text = "Échec de la sauvegarde : " + ex.Message;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }
    }

    private async void OnRestoreBackupClicked(object? sender, EventArgs e)
    {
        var backupPath = _reliabilityService.GetLatestBackupPath();
        if (backupPath is null)
        {
            BackupStatusLabel.Text = "Aucune sauvegarde disponible.";
            return;
        }

        var confirmed = await DisplayAlert("Restaurer une sauvegarde",
            "Le projet chargé sera remplacé par la dernière sauvegarde. Une copie de l'état actuel sera créée avant la restauration.",
            "Restaurer", "Annuler");
        if (!confirmed)
            return;

        var temporaryPath = Path.Combine(_reliabilityService.RootDirectory, "restore-safety-copy.chustaflorg");
        try
        {
            await using (var backupValidation = File.OpenRead(backupPath))
                _ = await _projectService.LoadAsync(backupValidation);
            _project.Slides = _slides.ToList();
            await _projectService.SaveAsync(_project, temporaryPath);
            await _reliabilityService.CreateBackupAsync(temporaryPath);
            await _reliabilityService.RestoreBackupAsync(backupPath, _reliabilityService.AutosavePath);
            await LoadProjectFromPathAsync(_reliabilityService.AutosavePath);
            BackupStatusLabel.Text = $"Restauration terminée. {_reliabilityService.GetBackupCount()} copie(s) conservée(s).";
            SetStatus("Sauvegarde restaurée avec succès.");
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Restore backup", ex);
            BackupStatusLabel.Text = "Restauration impossible : " + ex.Message;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }
    }

    private async void OnRunDiagnosticsClicked(object? sender, EventArgs e) => await RunDiagnosticsAsync();

    private Task RunDiagnosticsAsync()
    {
        try
        {
            var autosaveExists = File.Exists(_reliabilityService.AutosavePath);
            var backupCount = _reliabilityService.GetBackupCount();
            var projectValid = _slides.Count > 0 && _slides.All(slide => slide is not null && !string.IsNullOrWhiteSpace(slide.Title));
            var missingMedia = _slides.Count(slide =>
                (!string.IsNullOrWhiteSpace(slide.BackgroundPath) && !File.Exists(slide.BackgroundPath)) ||
                (!string.IsNullOrWhiteSpace(slide.BackgroundAudioPath) && !File.Exists(slide.BackgroundAudioPath)));
            var checks = new[]
            {
                $"Plateforme : {DeviceInfo.Platform}",
                $"Version : {AppInfo.VersionString}",
                $"Diapositives : {_slides.Count}",
                $"Projet : {(projectValid ? "OK" : "À vérifier")}",
                $"Autosauvegarde : {(autosaveExists ? "présente" : "absente")}",
                $"Sauvegardes de secours : {backupCount}",
                $"Médias importés : {_mediaAssets.Count}",
                $"Références média manquantes : {missingMedia}",
                $"Télécommande : {(_remoteServer is null ? "arrêtée" : "active")}"
            };
            ReliabilityStatusLabel.Text = string.Join(Environment.NewLine, checks);
            BackupStatusLabel.Text = $"{backupCount} sauvegarde(s) disponible(s).";
            DiagnosticsLogLabel.Text = File.Exists(_reliabilityService.CrashLogPath)
                ? string.Join(Environment.NewLine, File.ReadLines(_reliabilityService.CrashLogPath).TakeLast(8))
                : "Aucune erreur enregistrée.";
            if (missingMedia > 0 || !projectValid)
                ReliabilityStatusLabel.Text += Environment.NewLine + "Résultat : certaines vérifications nécessitent votre attention.";
        }
        catch (Exception ex)
        {
            _reliabilityService.LogError("Diagnostics", ex);
            ReliabilityStatusLabel.Text = "Diagnostic incomplet : " + ex.Message;
        }
        return Task.CompletedTask;
    }

    private void OnClearDiagnosticsClicked(object? sender, EventArgs e)
    {
        try
        {
            if (File.Exists(_reliabilityService.CrashLogPath))
                File.Delete(_reliabilityService.CrashLogPath);
            DiagnosticsLogLabel.Text = "Journal effacé.";
        }
        catch (Exception ex)
        {
            DiagnosticsLogLabel.Text = "Impossible d'effacer le journal : " + ex.Message;
        }
    }

    private async void OnStartRemoteHostClicked(object? sender, EventArgs e)
    {
        try
        {
            if (_remoteServer is not null)
            {
                RemoteConnectionStatusLabel.Text = "Serveur déjà actif.";
                return;
            }

            _activeSession ??= new LiveProductionSession(_slides.ToList(), _selectedIndex);
            _remoteServer = new RemoteControlService(_activeSession);
            await _remoteServer.StartAsync();
            _remoteBaseUrl = _remoteServer.BaseUrl;
            _remotePin = _remoteServer.Pin;
            RemoteHostAddressLabel.Text = "Adresse : " + _remoteServer.BaseUrl;
            RemotePinLabel.Text = "Code PIN : " + _remotePin;
            RemoteConnectionStatusLabel.Text = "Serveur actif · En attente du téléphone";
            SetStatus("Télécommande activée sur le réseau local.");
        }
        catch (Exception ex)
        {
            _remoteServer = null;
            RemoteConnectionStatusLabel.Text = "Démarrage impossible : " + ex.Message;
        }
    }

    private async void OnStopRemoteHostClicked(object? sender, EventArgs e)
    {
        if (_remoteServer is not null)
        {
            await _remoteServer.DisposeAsync();
            _remoteServer = null;
        }
        RemoteHostAddressLabel.Text = "Serveur arrêté";
        RemotePinLabel.Text = "Code PIN : —";
        RemoteConnectionStatusLabel.Text = "Serveur arrêté";
    }

    private async void OnConnectRemoteClicked(object? sender, EventArgs e)
    {
        try
        {
            var address = RemoteAddressEntry.Text?.Trim().TrimEnd('/');
            var pin = RemotePinEntry.Text?.Trim();
            if (string.IsNullOrWhiteSpace(address) || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrWhiteSpace(pin))
            {
                RemoteConnectionStatusLabel.Text = "Adresse ou code PIN invalide.";
                return;
            }

            var response = await _remoteHttp.GetStringAsync($"{address}/status?pin={Uri.EscapeDataString(pin)}");
            using var json = System.Text.Json.JsonDocument.Parse(response);
            if (!json.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new InvalidOperationException("Code PIN incorrect.");
            _remoteBaseUrl = address;
            _remotePin = pin;
            var current = json.RootElement.GetProperty("index").GetInt32() + 1;
            var count = json.RootElement.GetProperty("count").GetInt32();
            RemoteSlideStatusLabel.Text = $"Diapositive {current} / {count}";
            RemoteConnectionStatusLabel.Text = "Connecté à l'ordinateur hôte.";
        }
        catch (Exception ex)
        {
            _remoteBaseUrl = null;
            _remotePin = null;
            RemoteConnectionStatusLabel.Text = "Connexion impossible : " + ex.Message;
        }
    }

    private async Task SendRemoteCommandAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(_remoteBaseUrl) || string.IsNullOrWhiteSpace(_remotePin))
        {
            RemoteConnectionStatusLabel.Text = "Connectez-vous d'abord à l'ordinateur hôte.";
            return;
        }
        try
        {
            var url = $"{_remoteBaseUrl}/{command}?pin={Uri.EscapeDataString(_remotePin)}";
            var response = await _remoteHttp.GetStringAsync(url);
            using var json = System.Text.Json.JsonDocument.Parse(response);
            var root = json.RootElement;
            if (!root.GetProperty("ok").GetBoolean()) throw new InvalidOperationException("Commande refusée.");
            RemoteSlideStatusLabel.Text = $"Diapositive {root.GetProperty("index").GetInt32() + 1} / {root.GetProperty("count").GetInt32()}";
            RemoteConnectionStatusLabel.Text = "Télécommande connectée.";
        }
        catch (Exception ex)
        {
            RemoteConnectionStatusLabel.Text = "Connexion perdue : " + ex.Message;
        }
    }

    private async void OnRemotePreviousClicked(object? sender, EventArgs e) => await SendRemoteCommandAsync("previous");
    private async void OnRemoteNextClicked(object? sender, EventArgs e) => await SendRemoteCommandAsync("next");

    private void SetStatus(string message) => StatusLabel.Text = message;
}