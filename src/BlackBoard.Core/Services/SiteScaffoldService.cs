using System.Net;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public static class SiteScaffoldService
{
    public static (bool Created, string FilePath) EnsureStarterPage(LocalSite site)
    {
        if (string.IsNullOrWhiteSpace(site.DocumentRoot))
            return (false, string.Empty);

        Directory.CreateDirectory(site.DocumentRoot);

        // Copy chosen favicon into site root if available
        string faviconTag = string.Empty;
        if (site.HasFavicon)
        {
            try
            {
                string ext = Path.GetExtension(site.FaviconPath);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".ico";
                string destFavicon = Path.Combine(site.DocumentRoot, $"favicon{ext}");
                if (!File.Exists(destFavicon))
                    File.Copy(site.FaviconPath, destFavicon, overwrite: false);

                faviconTag = $"""<link rel="icon" href="/favicon{WebUtility.HtmlEncode(ext)}" />""";
            }
            catch
            {
                // Non-fatal if favicon cannot be copied
            }
        }

        string indexPhpPath = Path.Combine(site.DocumentRoot, "index.php");
        string indexHtmlPath = Path.Combine(site.DocumentRoot, "index.html");

        // Never overwrite an existing website's entry file
        if (File.Exists(indexPhpPath) || File.Exists(indexHtmlPath))
            return (false, File.Exists(indexPhpPath) ? indexPhpPath : indexHtmlPath);

        string safeDomain = WebUtility.HtmlEncode(site.Domain);
        string safeRoot = WebUtility.HtmlEncode(site.DocumentRoot);
        string safeServer = WebUtility.HtmlEncode(site.WebServer);
        string safeRuntime = WebUtility.HtmlEncode(site.Runtime);
        string safeDb = WebUtility.HtmlEncode(site.Database);

        string content = $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="UTF-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1.0" />
              <title>{{safeDomain}} — BlackBoard</title>
              {{faviconTag}}
              <style>
                :root { --bg: #0f1116; --card: #171a21; --border: #272c36; --text: #f1f5f9; --muted: #94a3b8; --accent: #2b88b8; --ok: #4ade80; }
                * { box-sizing: border-box; }
                body {
                  margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 24px;
                  font-family: "Segoe UI", system-ui, -apple-system, sans-serif;
                  background: radial-gradient(circle at top, #182334 0%, var(--bg) 55%);
                  color: var(--text);
                }
                .card {
                  width: 100%; max-width: 560px; background: var(--card); border: 1px solid var(--border);
                  border-radius: 16px; padding: 34px 32px; text-align: center;
                  box-shadow: 0 24px 60px rgba(0, 0, 0, 0.45);
                }
                .logo {
                  width: 64px; height: 64px; margin: 0 auto 18px; border-radius: 16px;
                  background: #111317; border: 1.5px solid var(--accent);
                  display: grid; place-items: center;
                  font-size: 28px; font-weight: 800; font-style: italic; color: var(--accent);
                  letter-spacing: -1px;
                }
                .badge {
                  display: inline-block; font-size: 11px; font-weight: 600; color: var(--ok);
                  background: rgba(74, 222, 128, 0.12); padding: 4px 10px; border-radius: 999px;
                  margin-bottom: 12px;
                }
                h1 { margin: 0 0 8px; font-size: 22px; font-weight: 700; }
                p { margin: 0 0 22px; font-size: 13.5px; color: var(--muted); line-height: 1.55; }
                .meta {
                  text-align: left; background: #111317; border: 1px solid var(--border);
                  border-radius: 10px; padding: 14px 16px; font-size: 12px;
                }
                .row { display: flex; justify-content: space-between; gap: 12px; padding: 5px 0; border-bottom: 1px solid #1e232d; }
                .row:last-child { border-bottom: none; }
                .k { color: var(--muted); }
                .v { color: var(--text); font-weight: 600; word-break: break-all; text-align: right; }
                footer { margin-top: 20px; font-size: 11.5px; color: #64748b; }
                footer strong { color: var(--accent); }
              </style>
            </head>
            <body>
              <main class="card">
                <div class="logo">BB</div>
                <span class="badge">● Local Site Active</span>
                <h1>Your new website is ready!</h1>
                <p>
                  <strong>{{safeDomain}}</strong> has been created with BlackBoard.
                  Replace <code>index.php</code> inside your document root to start building.
                </p>
                <div class="meta">
                  <div class="row"><span class="k">Domain</span><span class="v">{{safeDomain}}</span></div>
                  <div class="row"><span class="k">Web Server</span><span class="v">{{safeServer}}</span></div>
                  <div class="row"><span class="k">Runtime</span><span class="v">{{safeRuntime}} <?php echo '(PHP ' . PHP_VERSION . ')'; ?></span></div>
                  <div class="row"><span class="k">Database</span><span class="v">{{safeDb}}</span></div>
                  <div class="row"><span class="k">Document Root</span><span class="v">{{safeRoot}}</span></div>
                </div>
                <footer>Powered by <strong>BlackBoard</strong> • ElevantTech</footer>
              </main>
            </body>
            </html>
            """;

        File.WriteAllText(indexPhpPath, content);
        return (true, indexPhpPath);
    }
}
