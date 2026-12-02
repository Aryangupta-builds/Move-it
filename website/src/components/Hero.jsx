import { Download, Phone, Laptop, Files, Lock } from "./Icons.jsx";
import { RELEASES_URL } from "../hooks.js";
import { HERO } from "../content.js";

const LANES = [
  [Phone, Laptop, "Phone to laptop"],
  [Laptop, Laptop, "Laptop to laptop"],
  [Phone, Phone, "Phone to phone"]
];

// theme-aware illustration: the file turns into a lock while it travels (encrypted), and is a file again on arrival
function Transfers() {
  return (
    <div className="flow" role="img" aria-label="Encrypted files moving phone to laptop, laptop to laptop and phone to phone">
      <div className="flow-top">
        <span className="badge"><Lock />AES-256 encrypted</span>
        <span className="live"><i />Live</span>
      </div>
      {LANES.map(([A, B, label], i) => (
        <div className="lane" key={label} style={{ "--d": i * 1.1 + "s" }}>
          <span className="node"><A /></span>
          <span className="track">
            <i className="chip"><Files className="i-file" /><Lock className="i-lock" /></i>
          </span>
          <span className="node end"><B /></span>
          <span className="lane-label">{label}</span>
        </div>
      ))}
      <ul className="flow-foot">
        <li><Lock />End-to-end encrypted</li>
        <li>No cloud</li>
        <li>No account</li>
      </ul>
    </div>
  );
}

export default function Hero({ apk }) {
  return (
    <header className="hero" id="home">
      <div className="wrap hero-grid">
        <div className="hero-copy">
          <span className="eyebrow">{HERO.label}</span>
          <h1>{HERO.title}</h1>
          <p className="lead">{HERO.lead}</p>
          <p className="body-md">{HERO.body}</p>
          <div className="btns">
            <a className="btn primary" href={RELEASES_URL}><Download />Download for Windows</a>
            <a className="btn outline" href="#story">Discover Our Story</a>
          </div>
          <p className="aside">{HERO.small}</p>
        </div>
        <div className="hero-stage"><Transfers /></div>
      </div>
    </header>
  );
}
