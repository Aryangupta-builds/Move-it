import { Phone, Laptop, Lock, Check, Files } from "./Icons.jsx";
import { HERO, IOS } from "../content.js";
import { DownloadButtons } from "./Dl.jsx";

const ROWS = [
  [Phone, Laptop, "Holiday photos", "Phone to laptop", 1, "blue"],
  [Laptop, Laptop, "Work folder", "Laptop to laptop", 2, "violet"],
  [Phone, Phone, "Contacts and apps", "Phone to phone", 3, "green"]
];

// a calm picture of the app: a window with three encrypted transfers whose bars fill, plus a small "completed" card
function AppMock() {
  return (
    <div className="mock" role="img" aria-label="Move It showing three encrypted transfers in progress">
      <div className="mock-bar"><i /><i /><i /><span>Move It</span><em><Lock />Encrypted</em></div>
      <div className="mock-body">
        <aside className="mock-side">
          <b className="on">Home</b><b>Send</b><b>Receive</b><b>Backup</b><b>Settings</b>
        </aside>
        <div className="mock-main">
          <h3>Transfers</h3>
          {ROWS.map(([A, B, name, kind, n, c]) => (
            <div className="mrow" key={name} style={{ "--c": `var(--c-${c})`, "--n": n }}>
              <span className="mpair"><A /><i /><B /></span>
              <div className="mtxt"><strong>{name}</strong><small>{kind}</small><span className="mbar"><i /></span></div>
              <span className="mspeed">{[48, 31, 22][n - 1]} MB/s</span>
            </div>
          ))}
        </div>
      </div>
      <div className="mock-done"><span><Check /></span><div><strong>Transfer completed</strong><small>1,248 files, 6.3 GB</small></div></div>
    </div>
  );
}

export default function Hero({ os, apk }) {
  const req = os === "android" ? HERO.req.android : os === "windows" ? HERO.req.windows : HERO.req.windows + "  •  " + HERO.req.android;
  return (
    <header className="hero" id="home">
      <div className="hero-glow" aria-hidden="true" />
      <div className="wrap hero-c">
        <span className="pill"><i />{HERO.pill}</span>
        <h1>Move everything between <span className="grad">any device.</span></h1>
        <p className="lead">{HERO.lead}</p>
        <div className="btns center">
          <DownloadButtons os={os} apk={apk} />
        </div>
        <p className="req">{req}</p>
        <p className="ios-note">{IOS.note}</p>
        <ul className="routes" aria-label="What it moves">
          <li><Laptop />Laptop to laptop</li><li><Phone />Phone to laptop</li><li><Phone />Phone to phone</li><li><Files />Full migration</li>
        </ul>
      </div>
      <div className="wrap"><AppMock /></div>
    </header>
  );
}
