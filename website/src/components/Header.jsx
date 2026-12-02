import { useState } from "react";
import { useScrolled } from "../hooks.js";
import { WinBtn, AndBtn } from "./Dl.jsx";

const NAV = [["#story", "My Story"], ["#features", "Features"], ["#how", "How It Works"], ["#download", "Download"], ["#faq", "FAQ"]];

export default function Header({ os, apk }) {
  const [open, setOpen] = useState(false);
  const scrolled = useScrolled();
  return (
    <div className={"topbar" + (scrolled ? " scrolled" : "")}>
      <div className="wrap bar">
        <a className="brand" href="#home"><img src="logo.png" alt="" width="28" height="28" />MOVE IT</a>
        <button className="burger" aria-label={open ? "Close menu" : "Open menu"} aria-expanded={open} aria-controls="nv" onClick={() => setOpen(!open)}><span /></button>
        <nav id="nv" className={open ? "open" : ""} aria-label="Main" onClick={(e) => { if (e.target.closest("a")) setOpen(false); }}>
          {NAV.map(([h, t]) => <a key={h} href={h}>{t}</a>)}
          {os === "android" ? <AndBtn apk={apk} cls="cta" /> : os === "windows" ? <WinBtn cls="cta" /> : <a className="cta" href="#download">Download</a>}
        </nav>
      </div>
    </div>
  );
}
