import { useState } from "react";
import { useScrolled } from "../hooks.js";

const NAV = [["#story", "Why this exists"], ["#transfer", "Transfer"], ["#features", "Features"], ["#showcase", "The app"], ["#download", "Download"], ["#faq", "FAQ"]];

export default function Header({ apk }) {
  const [open, setOpen] = useState(false);
  const scrolled = useScrolled();
  return (
    <div className={"topbar" + (scrolled ? " scrolled" : "")}>
      <div className="wrap bar">
        <a className="brand" href="#home"><img src="logo.png" alt="" width="30" height="30" />MOVE IT</a>
        <button className="burger" aria-label={open ? "Close menu" : "Open menu"} aria-expanded={open} aria-controls="nv" onClick={() => setOpen(!open)}><span /></button>
        <nav id="nv" className={open ? "open" : ""} aria-label="Main" onClick={(e) => { if (e.target.tagName === "A") setOpen(false); }}>
          {NAV.map(([h, t]) => <a key={h} href={h}>{t}</a>)}
          <a className="cta dl-link" href={apk.url} download>Download for Android</a>
        </nav>
      </div>
    </div>
  );
}
