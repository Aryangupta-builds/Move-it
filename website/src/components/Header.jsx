import { useEffect, useState } from "react";
import { useScrolled } from "../hooks.js";
import { WinBtn, AndBtn } from "./Dl.jsx";

const NAV = [["#story", "Story"], ["#features", "Features"], ["#local-chat", "Local Chat"], ["#how", "How It Works"], ["#faq", "FAQ"], ["#download", "Download"]];

export default function Header({ os, apk }) {
  const [open, setOpen] = useState(false);
  const scrolled = useScrolled();
  const [dark, setDark] = useState(() => document.documentElement.dataset.theme === "dark");
  const toggle = () => {
    const t = dark ? "light" : "dark";
    document.documentElement.dataset.theme = t;
    try { localStorage.setItem("theme", t); } catch {}
    setDark(!dark);
  };
  useEffect(() => {
    if (!open) return;
    const esc = (e) => e.key === "Escape" && setOpen(false);
    document.body.style.overflow = "hidden";
    addEventListener("keydown", esc);
    return () => { document.body.style.overflow = ""; removeEventListener("keydown", esc); };
  }, [open]);
  return (
    <div className={"topbar" + (scrolled ? " scrolled" : "")}>
      <div className="wrap bar">
        <a className="brand" href="#home"><img src="logo.png" alt="" width="28" height="28" />Move It</a>
        <button className="theme" aria-label={dark ? "Use light theme" : "Use dark theme"} onClick={toggle}>{dark ? "☀" : "☾"}</button>
        <button className="burger" aria-label={open ? "Close menu" : "Open menu"} aria-expanded={open} aria-controls="nv" onClick={() => setOpen(!open)}><span /></button>
        <nav id="nv" className={open ? "open" : ""} aria-label="Main" onClick={(e) => { if (e.target.closest("a")) setOpen(false); }}>
          {NAV.map(([h, t]) => <a key={h} href={h}>{t}</a>)}
          {os === "android" ? <AndBtn apk={apk} cls="cta" /> : os === "windows" ? <WinBtn cls="cta" /> : <a className="cta" href="#download">Download</a>}
        </nav>
      </div>
    </div>
  );
}
