import { WindowsLogo, AndroidLogo } from "./Icons.jsx";
import { useRelease } from "../hooks.js";

// The right download button for the visitor's system: Windows logo on Windows, Android logo on Android, both on anything else.
export function WinBtn({ cls = "primary", label = "Download for Windows" }) {
  const rel = useRelease();
  return <a className={"btn " + cls} href={rel.url}><WindowsLogo />{label}</a>;
}
export function AndBtn({ apk, cls = "primary", label = "Download for Android" }) {
  return <a className={"btn " + cls} href={apk.url} download><AndroidLogo />{label}</a>;
}

export function DownloadButtons({ os, apk, light = false }) {
  const first = light ? "light" : "primary", second = light ? "ghost-dark" : "outline";
  if (os === "windows") return <WinBtn cls={first} />;
  if (os === "android") return <AndBtn apk={apk} cls={first} />;
  return <><WinBtn cls={first} /><AndBtn apk={apk} cls={second} /></>;
}
