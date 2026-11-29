namespace ChustaFlorg.Models;

public sealed class Slide
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "Nouvelle diapositive";
    public string Body { get; set; } = "Votre texte ici";
    public string? BackgroundPath { get; set; }
    public string BackgroundColor { get; set; } = "#111827";
    public string TextColor { get; set; } = "#FFFFFF";
    public string TitleFontFamily { get; set; } = "Arial";
    public double TitleFontSize { get; set; } = 23;
    public string TitleTextColor { get; set; } = "#D8B46A";
    public string TitleAlignment { get; set; } = "Centre";
    public double TitleX { get; set; } = 0.225;
    public double TitleY { get; set; } = 0.35;
    public double TitleWidth { get; set; } = 0.45;
    public double TitleHeight { get; set; } = 0.20;
    public string BodyFontFamily { get; set; } = "Arial";
    public double BodyFontSize { get; set; } = 32;
    public string BodyTextColor { get; set; } = "#FFFFFF";
    public string BodyAlignment { get; set; } = "Centre";
    public double BodyX { get; set; } = 0.175;
    public double BodyY { get; set; } = 0.31;
    public double BodyWidth { get; set; } = 0.55;
    public double BodyHeight { get; set; } = 0.28;
    public int DurationSeconds { get; set; }
    public string? BackgroundAudioPath { get; set; }
    public string Transition { get; set; } = "Fondu";
}