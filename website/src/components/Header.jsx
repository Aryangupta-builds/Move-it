import { useState } from "react";
import { useScrolled, RELEASES_URL } from "../hooks.js";

const NAV = [["#story", "Our Story"], ["#features", "Features"], ["#how", "How It Works"], ["#faq", "FAQ"]];

export default function Header() {
  const [open, setOpen] = useState(false);
  const scrolled = useScrolled();
  return (
    <div className={"topbar" + (scrolled ? " scrolled" : "")}>
      <div className="wrap bar">
        <a className="brand" href="#home"><img src="logo.png" alt="" width="28" height="28" />MOVE IT</a>
        <button className="burger" aria-label={open ? "Close menu" : "Open menu"} aria-expanded={open} aria-controls="nv" onClick={() => setOpen(!open)}><span /></button>
        <nav id="nv" className={open ? "open" : ""} aria-label="Main" onClick={(e) => { if (e.target.tagName === "A") setOpen(false); }}>
          {NAV.map(([h, t]) => <a key={h} href={h}>{t}</a>)}
          <a className="cta" href={RELEASES_URL}>Download for Windows</a>
        </nav>
      </div>
    </div>
  );
}
