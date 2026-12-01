import { Download } from "./Icons.jsx";
import { RELEASES_URL } from "../hooks.js";
import { HERO } from "../content.js";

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
      </div>
    </header>
  );
}
