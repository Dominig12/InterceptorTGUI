using System.Reflection;

namespace Interceptor.Host;

public static class DashboardAssets
{
    public static void MapDashboard(this WebApplication app)
    {
        Map("/", "index.html", "text/html; charset=utf-8");
        Map("/dashboard/style.css", "style.css", "text/css; charset=utf-8");
        Map("/dashboard/model.js", "model.js", "text/javascript; charset=utf-8");
        Map("/dashboard/app.js", "app.js", "text/javascript; charset=utf-8");
        Map("/dashboard/dataset-model.js", "dataset-model.js", "text/javascript; charset=utf-8");
        Map("/dashboard/datasets.js", "datasets.js", "text/javascript; charset=utf-8");
        Map("/dashboard/settings.js", "settings.js", "text/javascript; charset=utf-8");

        void Map(string route, string file, string contentType)
        {
            using var stream = typeof(DashboardAssets).Assembly
                .GetManifestResourceStream("InterceptorTGUI.Dashboard." + file)
                ?? throw new InvalidOperationException("Missing dashboard resource: " + file);
            using var reader = new StreamReader(stream);
            var contents = reader.ReadToEnd();
            app.MapGet(route, (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; " +
                    "base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
                return Results.Content(contents, contentType);
            });
        }
    }
}
