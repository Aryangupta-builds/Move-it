import { Download, Phone, Laptop, Files } from "./Icons.jsx";
import { RELEASES_URL } from "../hooks.js";
import { HERO } from "../content.js";

const LANES = [
  [Phone, Laptop, "Phone to laptop"],
  [Laptop, Laptop, "Laptop to laptop"],
  [Phone, Phone, "Phone to phone"]
];

// quiet, theme-aware illustration: three lanes, a file hops from one device to the next
function Transfers() {
  return (
    <div className="flow" role="img" aria-label="Files moving phone to laptop, laptop to laptop and phone to phone">
      {LANES.map(([A, B, label], i) => (
        <div className="lane" key={label} style={{ "--d": i * 0.8 + "s" }}>
          <span className="node"><A /></span>
          <span className="track"><i className="chip"><Files /></i></span>
          <span className="node end"><B /></span>
          <span className="lane-label">{label}</span>
        </div>
      ))}
      <p className="flow-note"><span className="dot" />Direct. Encrypted. No cloud.</p>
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
