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

    /// the page for a browser that was inside Web Chat
    public static string ChatClosed() => ChatEnded;

    const string ChatEnded = """
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover"><meta name="color-scheme" content="dark light"><title>Chat ended · Move It</title>
<style>
*{box-sizing:border-box}
:root{--bg:#101114;--card:#1c1e23;--line:#2a2d34;--txt:#f2f4f8;--dim:#9a9ca3}
@media(prefers-color-scheme:light){:root{--bg:#f3f5f9;--card:#fff;--line:#e4e8ef;--txt:#1b1b1b;--dim:#626466}}
body{margin:0;min-height:100vh;min-height:100dvh;display:flex;align-items:center;justify-content:center;padding:20px;text-align:center;line-height:1.5;font-family:"Segoe UI",system-ui,Roboto,sans-serif;color:var(--txt);background:radial-gradient(60% 50% at 20% 10%,rgba(62,145,255,.16),transparent),radial-gradient(60% 50% at 85% 90%,rgba(139,92,246,.14),transparent),var(--bg)}
main{width:100%;max-width:440px;background:var(--card);border:1px solid var(--line);border-radius:24px;padding:36px 28px;animation:up .5s ease-out both}
.ring{position:relative;width:104px;height:104px;margin:0 auto 20px}
.ring svg{position:absolute;inset:0;transform:rotate(-90deg)}
circle{fill:none;stroke:#8b5cf6;stroke-width:3;stroke-linecap:round;stroke-dasharray:302;animation:draw 1.2s .2s ease-out both}
img{position:absolute;width:60px;height:60px;left:22px;top:22px;animation:pop .6s .3s cubic-bezier(.2,1.4,.4,1) both}
h1{font-size:21px;margin:0 0 10px}
p{margin:0;color:var(--dim);font-size:15px}
.hint{margin-top:18px;padding-top:16px;border-top:1px solid var(--line);font-size:13px}
@keyframes up{from{opacity:0;transform:translateY(14px)}}
@keyframes draw{from{stroke-dashoffset:302}}
@keyframes pop{from{opacity:0;transform:scale(.5)}}
@media(prefers-reduced-motion:reduce){*{animation:none!important}}
</style></head><body><main>
<div class="ring"><svg viewBox="0 0 104 104" aria-hidden="true"><circle cx="52" cy="52" r="48"/></svg><img alt="Move It" src="data:image/png;base64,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"></div>
<h1>This temporary chat has been ended</h1>
<p>Every message in this chat has been wiped and nothing was saved.</p>
<p class="hint">To chat again, start a new Move It Temporary Chat on the host device and open the new link.</p>
</main></body></html>
""";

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
