import { WindowsLogo, Windows11Logo, AndroidLogo } from "./Icons.jsx";
import { useRelease, useWinVer } from "../hooks.js";

// The Windows button shows the Windows 11 logo on Windows 11 and the Windows 10 logo everywhere else.
export function WinBtn({ cls = "primary", label = "Download for Windows" }) {
  const rel = useRelease();
  const ver = useWinVer();
  return <a className={"btn " + cls} href={rel.url}>{ver === "11" ? <Windows11Logo /> : <WindowsLogo />}{label}</a>;
}
export function AndBtn({ apk, cls = "primary", label = "Download for Android" }) {
  return <a className={"btn " + cls} href={apk.url} download><AndroidLogo />{label}</a>;
}

// What the visitor sees first: their own system's button is the highlighted one.
//  Android: only the Android button on top (the Windows one is at the very bottom of the page).
//  Windows: only the Windows button on top (the Android one is at the bottom).
//  Anything else: both.
export function DownloadButtons({ os, apk, light = false }) {
  const first = light ? "light" : "primary", second = light ? "ghost-dark" : "outline";
  if (os === "windows") return <WinBtn cls={first} />;
  if (os === "android") return <AndBtn apk={apk} cls={first} />;
  return <><WinBtn cls={first} /><AndBtn apk={apk} cls={second} /></>;
}

// The bottom of the page has both buttons; the visitor's own system comes first and is highlighted.
export function BottomButtons({ os, apk }) {
  if (os === "android") return <><AndBtn apk={apk} cls="primary" /><WinBtn cls="outline" /></>;
  return <><WinBtn cls="primary" /><AndBtn apk={apk} cls="outline" /></>;
}
