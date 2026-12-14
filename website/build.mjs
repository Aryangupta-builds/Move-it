// Static site: copy only the files the new website uses into dist/ (the folder the GitHub workflow publishes).
// Old React files left in the repo (src, public, vite.config.js) are ignored.
import { cpSync, mkdirSync, rmSync } from "node:fs";

const FILES = [
  "index.html", "features.html", "download.html", "credits.html", "privacy.html", "terms.html",
  "style.css", "page.css", "site.js", "sound.js", "pages.js", "shots.js",
  "logo.png", "claude-logo.png", "chatgpt-logo.png",
  "screens", "fonts", "get",
];

rmSync("dist", { recursive: true, force: true });
mkdirSync("dist");
for (const f of FILES) cpSync(f, "dist/" + f, { recursive: true });
