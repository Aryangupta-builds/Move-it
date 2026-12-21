// Receives a problem report from the app and opens a GitHub issue.
// Secret: GITHUB_TOKEN (fine-grained, this repo only, Issues: read and write). Variable: REPO (owner/name).
const seen = new Map(); // best-effort throttle per Worker instance

export default {
  async fetch(request, env) {
    if (request.method !== "POST") return new Response("Not found", { status: 404 });
    const ip = request.headers.get("CF-Connecting-IP") || "";
    if (Date.now() - (seen.get(ip) || 0) < 60000) return new Response("Slow down", { status: 429 });
    const raw = await request.text();
    if (raw.length > 8000) return new Response("Too large", { status: 413 });
    let d;
    try { d = JSON.parse(raw); } catch { return new Response("Bad request", { status: 400 }); }
    const clean = (v, n) => String(v || "").slice(0, n).replace(/`/g, "'");
    const text = clean(d.text, 3000).trim();
    if (text.length < 5) return new Response("Bad request", { status: 400 });
    const fence = "```";
    const res = await fetch(`https://api.github.com/repos/${env.REPO}/issues`, {
      method: "POST",
      headers: { Authorization: `Bearer ${env.GITHUB_TOKEN}`, Accept: "application/vnd.github+json", "User-Agent": "moveit-report" },
      body: JSON.stringify({
        title: "App report: " + text.split("\n")[0].slice(0, 60).replace(/@/g, "(at)"),
        body: `${fence}\n${text}\n\nVersion: ${clean(d.version, 20)}\nOS: ${clean(d.os, 80)}\n${clean(d.error, 800)}\n${fence}`,
      }),
    });
    if (!res.ok) return new Response("Failed", { status: 502 });
    seen.set(ip, Date.now());
    return new Response("OK");
  },
};
