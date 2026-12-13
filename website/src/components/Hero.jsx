import { HERO } from "../content.js";
import { WinBtn, AndBtn } from "./Dl.jsx";

export default function Hero({ apk }) {
  return (
    <header className="hero" id="home"><div className="wrap">
      <div className="intro">
        <p className="muted">{HERO.eyebrow}</p>
        <h1>{HERO.title[0]}<br />{HERO.title[1]}</h1>
        <p className="lead">{HERO.lead}</p>
        <div className="btns"><WinBtn /><AndBtn apk={apk} cls="outline" label="Get Android App" /></div>
        <p className="muted">{HERO.req}</p>
      </div>
      {/* one figure per device, so a phone and a tablet can be added beside the laptop later */}
      <div className="devices">
        <figure className="laptop">
          <div className="lid">
            {["light", "dark"].map((t) => <img key={t} className={"shot-" + t} src={`screens/home-${t}.webp`} width="1366" height="764" alt="Move It home screen on a Windows laptop, with Send and Receive cards" />)}
          </div>
          <div className="deck" aria-hidden="true" />
        </figure>
      </div>
      <ul className="routes">{HERO.routes.map((r) => <li key={r}>{r}</li>)}</ul>
    </div></header>
  );
}
