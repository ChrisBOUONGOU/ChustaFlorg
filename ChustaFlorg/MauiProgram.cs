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


            // Rend le fond natif des WebView Windows transparent pour laisser voir la diapositive.
#if WINDOWS
            Microsoft.Maui.Handlers.WebViewHandler.Mapper.AppendToMapping("TransparentSlideWebView", (handler, view) =>
            {
                handler.PlatformView.DefaultBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            });
#endif

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}
