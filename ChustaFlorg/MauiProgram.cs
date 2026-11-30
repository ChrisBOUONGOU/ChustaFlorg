using Microsoft.Extensions.Logging;

namespace ChustaFlorg
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });


            // Synchronise le fond natif WebView2 avec la couleur MAUI du contrôle.
#if WINDOWS
            Microsoft.Maui.Handlers.WebViewHandler.Mapper.AppendToMapping("SlideBackgroundWebView", (handler, view) =>
            {
                var background = view.BackgroundColor ?? Colors.Transparent;
                handler.PlatformView.DefaultBackgroundColor = Windows.UI.Color.FromArgb(
                    (byte)(background.Alpha * 255),
                    (byte)(background.Red * 255),
                    (byte)(background.Green * 255),
                    (byte)(background.Blue * 255));
            });
#endif

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}
