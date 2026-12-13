import { Phone, Laptop } from "./Icons.jsx";
import { HERO } from "../content.js";
import { WinBtn, AndBtn } from "./Dl.jsx";

// an illustration of the transfer screen: no speeds or counts, because none are real
const ROWS = [[Phone, Laptop, "Photos", "Phone to PC"], [Laptop, Laptop, "Work folder", "PC to PC"], [Phone, Phone, "Contacts", "Phone to Phone"]];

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
      <div className="mock" role="img" aria-label="Illustration of the Move It transfer screen">
        <p>Transfers</p>
        {ROWS.map(([A, B, name, kind], i) => (
          <div className="mrow" key={name} style={{ "--n": i }}>
            <span className="pair"><A /><B /></span><div><strong>{name}</strong><small>{kind}</small><i className="pbar" /></div>
          </div>
        ))}
      </div>
      <ul className="routes">{HERO.routes.map((r) => <li key={r}>{r}</li>)}</ul>
    </div></header>
  );
}
