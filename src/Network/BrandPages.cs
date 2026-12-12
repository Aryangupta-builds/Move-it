using System.Text;

namespace MoveIt;

// Move It's own pages for the browser: "Page not found" and "The server has been closed".
// Plain HTML + CSS only (no script, no outside files), so they also work under the strict content-security rules of the share link.
// Light and dark follow the browser. No names, paths or file lists are ever put on these pages.
static class BrandPages
{
    /// the page a browser sees for any wrong address (404)
    public static string NotFound() => Build(
        "404", "Page not found",
        "This address does not lead anywhere on Move It. The link may be mistyped, or it was for something that has already ended.",
        "Open the link again from the device that shared it, or ask for a fresh one.", "#f59e0b");

    /// the page a browser sees after the server was closed (Stop, timer ended, or the app was closed)
    public static string Closed(string? why = null) => Build(
        "Closed", "The server has been closed",
        string.IsNullOrWhiteSpace(why) ? "Sharing has stopped, so this link no longer works. Nothing is kept on the other device." : Esc(why!),
        "If you still need it, ask the sender to start sharing again and send you the new link.", "#ef4444");

    /// the same as Closed, for a browser that was inside Web Chat
    public static string ChatClosed() => Build(
        "Closed", "This temporary chat has ended",
        "The server has been closed. Every message in this chat has been wiped and nothing was saved.",
        "To chat again, start a new Move It Temporary Chat on the host device and open the new link.", "#ef4444");

    static string Esc(string s) => System.Net.WebUtility.HtmlEncode(s);

    static string Build(string badge, string title, string text, string hint, string color) => $$$"""
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover"><meta name="color-scheme" content="dark light"><meta name="robots" content="noindex,nofollow"><title>{{{Esc(title)}}} · Move It</title>
<style>
*{box-sizing:border-box}
:root{--bg:#101114;--card:#1c1e23;--line:#2a2d34;--txt:#f2f4f8;--dim:#9a9ca3;--acc:#3e91ff}
@media(prefers-color-scheme:light){:root{--bg:#f3f5f9;--card:#fff;--line:#e4e8ef;--txt:#1b1b1b;--dim:#626466;--acc:#1a73e8}}
html,body{margin:0;min-height:100%}
body{font-family:"Segoe UI Variable","Segoe UI",system-ui,-apple-system,Roboto,sans-serif;color:var(--txt);background:var(--bg);min-height:100vh;min-height:100dvh;display:flex;align-items:center;justify-content:center;padding:max(20px,env(safe-area-inset-top)) 20px max(20px,env(safe-area-inset-bottom));line-height:1.5}
main{width:100%;max-width:440px;background:var(--card);border:1px solid var(--line);border-radius:24px;padding:36px 28px;text-align:center}
.mark{display:inline-flex;align-items:center;gap:8px;font-weight:700;font-size:15px;color:var(--dim);margin-bottom:22px}
.mark i{width:22px;height:22px;border-radius:7px;background:var(--acc);display:inline-block}
.badge{display:inline-block;font-size:44px;font-weight:800;letter-spacing:1px;color:{{{color}}};margin:4px 0 6px}
h1{font-size:22px;margin:0 0 10px;font-weight:650}
p{margin:0 0 10px;color:var(--dim);font-size:15px}
.hint{margin-top:18px;padding-top:16px;border-top:1px solid var(--line);font-size:13px}
</style></head><body><main role="main">
<div class="mark"><i></i>Move It</div>
<div class="badge">{{{Esc(badge)}}}</div>
<h1>{{{Esc(title)}}}</h1>
<p>{{{text}}}</p>
<p class="hint">{{{Esc(hint)}}}</p>
</main></body></html>
""";
}
