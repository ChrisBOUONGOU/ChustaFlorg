using ChustaFlorg.Models;
using Microsoft.Maui.Controls;
using System.Net;
using System.Text.RegularExpressions;

namespace ChustaFlorg;

public enum LiveScreenRole
{
    Public,
    Operator,
    Stage
}

public sealed class LiveProductionSession
{
    public IReadOnlyList<Slide> Slides { get; }
    public int CurrentIndex { get; private set; }
    public event Action? Changed;
    public void NotifyContentChanged() => Changed?.Invoke();

    public LiveProductionSession(IReadOnlyList<Slide> slides, int startIndex)
    {
        Slides = slides;
        CurrentIndex = Math.Clamp(startIndex, 0, Math.Max(0, slides.Count - 1));
    }

    public void Move(int offset)
    {
        if (Slides.Count == 0) return;
        var next = Math.Clamp(CurrentIndex + offset, 0, Slides.Count - 1);
        if (next == CurrentIndex) return;
        CurrentIndex = next;
        Changed?.Invoke();
    }

    public void GoTo(int index)
    {
        if (Slides.Count == 0) return;
        var next = Math.Clamp(index, 0, Slides.Count - 1);
        if (next == CurrentIndex) return;
        CurrentIndex = next;
        Changed?.Invoke();
    }
}

public sealed class LivePage : ContentPage
{
    private readonly LiveProductionSession _session;
    private readonly LiveScreenRole _role;
    private readonly Grid _root = new();
    private readonly AbsoluteLayout _publicCanvas = new();
    private readonly Image _background = new() { Aspect = Aspect.AspectFill, Opacity = 0.72, IsVisible = false };
    private readonly Label _title = new() { FontSize = 26, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#D8B46A"), HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label _body = new() { FontSize = 42, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };
    private readonly Dictionary<Guid, Label> _customLabels = new();
    private readonly Label _counter = new() { FontSize = 13, TextColor = Color.FromArgb("#CBD5E1"), HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label _nextTitle = new() { FontSize = 20, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#D8B46A"), HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label _nextBody = new() { FontSize = 27, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };

    public LivePage(LiveProductionSession session, LiveScreenRole role)
    {
        _session = session;
        _role = role;
        BackgroundColor = Color.FromArgb("#080B12");
        Title = role switch
        {
            LiveScreenRole.Public => "Écran public",
            LiveScreenRole.Operator => "Écran opérateur",
            _ => "Écran de scène"
        };

        BuildLayout();
        _session.Changed += OnSessionChanged;
        UpdateScreen();
    }

    private void BuildLayout()
    {
        if (_role == LiveScreenRole.Public)
        {
            _publicCanvas.Children.Add(_background);
            AbsoluteLayout.SetLayoutBounds(_background, new Rect(0, 0, 1, 1));
            AbsoluteLayout.SetLayoutFlags(_background, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            _publicCanvas.Children.Add(_title);
            AbsoluteLayout.SetLayoutBounds(_title, new Rect(0.14, 0.16, 0.60, 0.24));
            AbsoluteLayout.SetLayoutFlags(_title, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            _publicCanvas.Children.Add(_body);
            AbsoluteLayout.SetLayoutBounds(_body, new Rect(0.06, 0.49, 0.70, 0.36));
            AbsoluteLayout.SetLayoutFlags(_body, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            Content = _publicCanvas;
            return;
        }
        else if (_role == LiveScreenRole.Stage)
        {
            var heading = new Label { Text = "ÉCRAN DE SCÈNE · DIAPOSITIVE ACTUELLE ET SUIVANTE", FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#D8B46A"), HorizontalTextAlignment = TextAlignment.Center };
            var current = new VerticalStackLayout { Spacing = 12, Children = { new Label { Text = "EN COURS", FontSize = 12, TextColor = Color.FromArgb("#94A3B8"), HorizontalTextAlignment = TextAlignment.Center }, _title, _body } };
            var next = new VerticalStackLayout { Spacing = 12, Children = { new Label { Text = "À SUIVRE", FontSize = 12, TextColor = Color.FromArgb("#94A3B8"), HorizontalTextAlignment = TextAlignment.Center }, _nextTitle, _nextBody } };
            var columns = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 36, Padding = 30 };
            columns.Add(current, 0);
            columns.Add(next, 1);
            _root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            _root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            _root.Add(heading, 0, 0);
            _root.Add(columns, 0, 1);
        }
        else
        {
            var previous = new Button { Text = "← Précédente", BackgroundColor = Color.FromArgb("#202C40"), TextColor = Colors.White };
            previous.Clicked += (_, _) => _session.Move(-1);
            var next = new Button { Text = "Suivante →", BackgroundColor = Color.FromArgb("#7A1F3D"), TextColor = Colors.White, FontAttributes = FontAttributes.Bold };
            next.Clicked += (_, _) => _session.Move(1);
            var close = new Button { Text = "Fermer", BackgroundColor = Color.FromArgb("#30202A"), TextColor = Colors.White };
            close.Clicked += (_, _) => CloseThisWindow();

            var controls = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
            controls.Add(previous, 0);
            controls.Add(next, 1);
            controls.Add(close, 2);

            var content = new VerticalStackLayout
            {
                Padding = 32,
                Spacing = 20,
                Children = { new Label { Text = "ÉCRAN OPÉRATEUR", FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#D8B46A") }, _title, _body, _counter, controls }
            };
            content.VerticalOptions = LayoutOptions.Center;
            _root.Children.Add(content);
        }

        Content = _root;
    }

    private static string? ExtractHtmlTextColor(string tag)
    {
        // Le WebView peut produire du HTML avec une couleur hexadécimale ou rgb().
        var hex = Regex.Match(tag, @"(?:color\s*[:=]\s*['""]?|#)(#[0-9a-fA-F]{6})", RegexOptions.IgnoreCase);
        if (hex.Success) return hex.Groups[1].Value;

        var shortHex = Regex.Match(tag, @"color\s*=\s*['""]?#([0-9a-fA-F]{3})", RegexOptions.IgnoreCase);
        if (shortHex.Success)
        {
            var value = shortHex.Groups[1].Value;
            return "#" + string.Concat(value.Select(ch => new string(ch, 2)));
        }

        var rgb = Regex.Match(tag, @"color\s*:\s*rgb\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*\)", RegexOptions.IgnoreCase);
        if (rgb.Success &&
            int.TryParse(rgb.Groups[1].Value, out var red) &&
            int.TryParse(rgb.Groups[2].Value, out var green) &&
            int.TryParse(rgb.Groups[3].Value, out var blue) &&
            red <= 255 && green <= 255 && blue <= 255)
            return $"#{red:X2}{green:X2}{blue:X2}";

        return null;
    }

    private static FormattedString CreateLiveFormattedText(string? html, string plainText, string defaultColor)
    {
        var formatted = new FormattedString();
        if (string.IsNullOrWhiteSpace(html))
        {
            formatted.Spans.Add(new Span { Text = plainText, TextColor = Color.FromArgb(defaultColor) });
            return formatted;
        }
        var bold = false; var italic = false; var color = defaultColor;
        foreach (Match token in Regex.Matches(html, @"<[^>]+>|[^<]+"))
        {
            var value = token.Value;
            if (value.StartsWith("<"))
            {
                var tag = value.ToLowerInvariant();
                if (tag.StartsWith("<b") || tag.StartsWith("<strong")) bold = true;
                if (tag.StartsWith("</b") || tag.StartsWith("</strong")) bold = false;
                if (tag.StartsWith("<i") || tag.StartsWith("<em")) italic = true;
                if (tag.StartsWith("</i") || tag.StartsWith("</em")) italic = false;
                var parsedColor = ExtractHtmlTextColor(value);
                if (parsedColor is not null) color = parsedColor;
                if (tag.StartsWith("</span") || tag.StartsWith("</font")) color = defaultColor;
                if (tag.StartsWith("<br") || tag.StartsWith("</div") || tag.StartsWith("</p")) formatted.Spans.Add(new Span { Text = Environment.NewLine });
            }
            else
            {
                var decoded = WebUtility.HtmlDecode(value);
                if (decoded.Length > 0) formatted.Spans.Add(new Span { Text = decoded, FontAttributes = (bold ? FontAttributes.Bold : FontAttributes.None) | (italic ? FontAttributes.Italic : FontAttributes.None), TextColor = Color.FromArgb(color) });
            }
        }
        return formatted;
    }

    private static FormattedString CreateLiveFormattedText(SlideTextElement item)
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
                var parsedColor = ExtractHtmlTextColor(value);
                if (parsedColor is not null) color = parsedColor;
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

    private void OnSessionChanged() => MainThread.BeginInvokeOnMainThread(UpdateScreen);

    private void UpdateScreen()
    {
        if (_session.Slides.Count == 0) return;
        var slide = _session.Slides[_session.CurrentIndex];
        BackgroundColor = Color.FromArgb(slide.BackgroundColor);
        _background.Source = !string.IsNullOrWhiteSpace(slide.BackgroundPath) && File.Exists(slide.BackgroundPath)
            ? ImageSource.FromFile(slide.BackgroundPath)
            : null;
        _background.IsVisible = _background.Source is not null;

        _title.IsVisible = slide.TitleVisible;
        _body.IsVisible = slide.BodyVisible;
        _title.FormattedText = CreateLiveFormattedText(slide.TitleHtmlContent, slide.Title, slide.TitleTextColor);
        _title.FontFamily = slide.TitleFontFamily;
        _title.FontSize = slide.TitleFontSize;
        _title.TextColor = Color.FromArgb(slide.TitleTextColor);
        _title.HorizontalTextAlignment = slide.TitleAlignment switch
        {
            "Gauche" => TextAlignment.Start,
            "Droite" => TextAlignment.End,
            _ => TextAlignment.Center
        };
        _body.FormattedText = CreateLiveFormattedText(slide.BodyHtmlContent, slide.Body, slide.BodyTextColor);
        _body.FontFamily = slide.BodyFontFamily;
        _body.FontSize = slide.BodyFontSize;
        _body.TextColor = Color.FromArgb(slide.BodyTextColor);
        _body.HorizontalTextAlignment = slide.BodyAlignment switch
        {
            "Gauche" => TextAlignment.Start,
            "Droite" => TextAlignment.End,
            _ => TextAlignment.Center
        };
        if (_role == LiveScreenRole.Public)
        {
            // Conserve exactement la même géométrie et les mêmes limites que l'aperçu.
            AbsoluteLayout.SetLayoutFlags(_title, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            AbsoluteLayout.SetLayoutFlags(_body, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
            AbsoluteLayout.SetLayoutBounds(_title, new Rect(slide.TitleX, slide.TitleY, slide.TitleWidth, slide.TitleHeight));
            AbsoluteLayout.SetLayoutBounds(_body, new Rect(slide.BodyX, slide.BodyY, slide.BodyWidth, slide.BodyHeight));
            foreach (var stale in _customLabels.Keys.Where(id => slide.TextElements.All(item => item.Id != id)).ToList())
            {
                _publicCanvas.Children.Remove(_customLabels[stale]); _customLabels.Remove(stale);
            }
            foreach (var item in slide.TextElements)
            {
                if (!_customLabels.TryGetValue(item.Id, out var label))
                {
                    label = new Label { LineBreakMode = LineBreakMode.WordWrap, VerticalTextAlignment = TextAlignment.Center };
                    _customLabels[item.Id] = label; _publicCanvas.Children.Add(label);
                }
                label.FormattedText = CreateLiveFormattedText(item); label.FontFamily = item.FontFamily; label.FontSize = item.FontSize; label.TextColor = Color.FromArgb(item.TextColor);
                label.HorizontalTextAlignment = item.Alignment switch { "Gauche" => TextAlignment.Start, "Droite" => TextAlignment.End, _ => TextAlignment.Center };
                AbsoluteLayout.SetLayoutFlags(label, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.All);
                AbsoluteLayout.SetLayoutBounds(label, new Rect(item.X, item.Y, item.Width, item.Height));
            }
        }
        _counter.Text = $"Diapositive {_session.CurrentIndex + 1} / {_session.Slides.Count}";

        var nextIndex = _session.CurrentIndex + 1;
        if (nextIndex < _session.Slides.Count)
        {
            var nextSlide = _session.Slides[nextIndex];
            _nextTitle.FormattedText = CreateLiveFormattedText(nextSlide.TitleHtmlContent, nextSlide.Title, nextSlide.TitleTextColor);
            _nextTitle.FontFamily = nextSlide.TitleFontFamily;
            _nextTitle.FontSize = nextSlide.TitleFontSize;
            _nextTitle.TextColor = Color.FromArgb(nextSlide.TitleTextColor);
            _nextBody.FormattedText = CreateLiveFormattedText(nextSlide.BodyHtmlContent, nextSlide.Body, nextSlide.BodyTextColor);
            _nextBody.FontFamily = nextSlide.BodyFontFamily;
            _nextBody.FontSize = nextSlide.BodyFontSize;
            _nextBody.TextColor = Color.FromArgb(nextSlide.BodyTextColor);
        }
        else
        {
            _nextTitle.Text = "Fin de la présentation";
            _nextBody.Text = "Aucune diapositive suivante";
        }
    }

    private void CloseThisWindow()
    {
        var window = Application.Current?.Windows.FirstOrDefault(candidate => candidate.Page == this);
        if (window is not null)
            Application.Current?.CloseWindow(window);
        else
            MainThread.BeginInvokeOnMainThread(async () => await Navigation.PopModalAsync());
    }

    protected override void OnDisappearing()
    {
        _session.Changed -= OnSessionChanged;
        base.OnDisappearing();
    }
}