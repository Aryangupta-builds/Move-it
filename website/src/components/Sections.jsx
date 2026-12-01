import { useReveal, fmtMB } from "../hooks.js";
import { FAQ, PRIVACY_NOTE, SAMSUNG_NOTE } from "../content.js";
import * as I from "./Icons.jsx";

function Rv({ as: T = "div", className = "", delay = 0, children, ...p }) {
  const ref = useReveal();
  return <T ref={ref} className={"rv " + className} style={delay ? { transitionDelay: delay + "ms" } : undefined} {...p}>{children}</T>;
}

function Head({ eyebrow, title, sub }) {
  return (
    <Rv className="head">
      {eyebrow && <span className="eyebrow">{eyebrow}</span>}
      <h2>{title}</h2>
      {sub && <p className="sub">{sub}</p>}
    </Rv>
  );
}

// ---------- transfer directions: large visual rows, not small cards ----------
const Phone = ({ x, y = 0, s = 1 }) => (
  <g transform={`translate(${x} ${y}) scale(${s})`}>
    <rect width="60" height="108" rx="12" fill="#202329" stroke="#4388FF" strokeWidth="2.4" />
    <rect x="9" y="16" width="42" height="8" rx="4" fill="#4388FF" /><rect x="9" y="32" width="30" height="6" rx="3" fill="#343840" /><rect x="9" y="44" width="36" height="6" rx="3" fill="#343840" />
  </g>
);
const Laptop = ({ x, y = 0 }) => (
  <g transform={`translate(${x} ${y})`}>
    <rect x="12" width="136" height="88" rx="8" fill="#202329" stroke="#4388FF" strokeWidth="2.4" />
    <rect x="24" y="14" width="64" height="9" rx="4" fill="#4388FF" /><rect x="24" y="32" width="44" height="6" rx="3" fill="#343840" />
    <path d="M0 98h160l-12 12H12z" fill="#181A1F" stroke="#4388FF" strokeWidth="2.4" strokeLinejoin="round" />
  </g>
);
const Arrow = ({ x1, x2, y, back }) => (
  <g stroke="#4388FF" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" fill="none">
    <path d={`M${x1} ${y}H${x2}`} className="dash" strokeDasharray="7 9" />
    <path d={back ? `M${x1 + 10} ${y - 9}L${x1} ${y}l10 9` : `M${x2 - 10} ${y - 9}L${x2} ${y}l-10 9`} />
  </g>
);

const DIRS = [
  { id: "phone-pc", title: "Phone to PC", text: "Send photos, videos, documents and other files from your Android phone to your Windows laptop. Pair with a QR code, pick your files and watch the progress.", art: <><Phone x={30} y={26} /><Arrow x1={118} x2={226} y={80} /><Laptop x={250} y={36} /></> },
  { id: "pc-phone", title: "PC to Phone", text: "Receive files and whole folders from your Windows laptop on your Android phone. The phone always asks you to accept before anything arrives.", art: <><Laptop x={20} y={36} /><Arrow x1={190} x2={298} y={80} /><Phone x={322} y={26} /></> },
  { id: "phone-phone", title: "Phone to Phone", text: "Share files between two Android phones, or move photos, contacts, call history, calendar and apps to a new phone. Both phones show a 4-digit code to compare.", art: <><Phone x={70} y={26} /><Arrow x1={152} x2={256} y={80} /><Phone x={280} y={26} /></> },
];

export function Transfer() {
  return (
    <section id="transfer"><div className="wrap">
      <Head eyebrow="Transfer" title="Every direction, one app." sub="Three ways to move your files, the same simple steps on each." />
      <div className="dirs">
        {DIRS.map((d, i) => (
          <Rv key={d.id} className={"dir" + (i % 2 ? " flip" : "")}>
            <div className="dir-art"><svg viewBox="0 0 400 150" role="img" aria-label={d.title}>{d.art}</svg></div>
            <div className="dir-text">
              <h3>{d.title}</h3><p>{d.text}</p>
              <div className="btns"><a className="btn primary sm" href="#download">Get MOVE IT</a><a className="btn ghost sm" href="#how">How it works</a></div>
            </div>
          </Rv>
        ))}
      </div>
    </div></section>
  );
}

// ---------- how it works ----------
const STEPS = [
  [I.Link, "Connect Devices", "Connect with a QR code, a nearby search or a typed address, over Wi-Fi or a USB cable."],
  [I.Select, "Select Files", "Choose the photos, videos, documents or other files you want to move."],
  [I.Play, "Start Transfer", "Start the transfer and follow its progress. The receiving device asks you to accept first."],
  [I.Check, "Transfer Complete", "Your files arrive on the other device and the transfer is saved in History."],
];
export function How() {
  return (
    <section id="how" className="alt"><div className="wrap">
      <Head eyebrow="How it works" title="Four steps. The same on every route." />
      <ol className="steps">
        {STEPS.map(([Ic, t, p], i) => (
          <Rv as="li" key={t} className="step" delay={i * 90}>
            <span className="num">0{i + 1}</span><Ic className="ico" /><h3>{t}</h3><p>{p}</p>
          </Rv>
        ))}
      </ol>
    </div></section>
  );
}

// ---------- features (only what the app really does) ----------
const FEATS = [
  [I.Wifi, "Wireless transfers", "Over the same Wi-Fi, or one phone joins the other's hotspot. On Android 10 or newer there is also Wi-Fi Direct."],
  [I.Usb, "USB transfer support", "Use a USB cable with USB tethering. The app shows the steps."],
  [I.Qr, "QR code pairing", "Scan a code to connect. No camera? Type the 6-digit code instead."],
  [I.Folder, "Folder transfers", "Send chosen files, or whole folders from the laptop, with their structure kept."],
  [I.History, "Transfer history", "Every transfer is saved with its result, so you can look back."],
  [I.Gauge, "Live progress", "Size, speed and time left are shown while a transfer runs."],
  [I.Bolt, "Speed and remaining time", "See how fast it goes and how long it will take."],
  [I.Lock, "Privacy-focused, local", "Files go directly between your devices. No account, no cloud, no ads."],
];
export function Features() {
  return (
    <section id="features"><div className="wrap">
      <Head eyebrow="Features" title="What matters, and nothing you do not need." />
      <div className="feats">
        {FEATS.map(([Ic, t, p], i) => (
          <Rv key={t} className="feat" delay={(i % 4) * 70}><Ic className="ico" /><div><h3>{t}</h3><p>{p}</p></div></Rv>
        ))}
      </div>
    </div></section>
  );
}

// ---------- showcase: the real screenshots are not ready yet, so these stay as "Coming soon" frames ----------
const SHOTS = [["Home", "Three ways to transfer"], ["Phone to PC", "Choose files and send"], ["PC to Phone", "Accept incoming files"], ["Phone to Phone", "Send and receive"], ["Pairing", "QR code or address"], ["Progress", "Live speed and files"]];
export function Showcase() {
  return (
    <section id="showcase" className="alt"><div className="wrap">
      <Head eyebrow="The app" title="See MOVE IT in action." sub="Screenshots of the real app are coming soon. We only show screens that exist, so these frames stay empty until then." />
      <Rv className="shots" role="list" aria-label="App screenshots, coming soon">
        {SHOTS.map(([t, s]) => (
          <div className="shot" role="listitem" key={t}>
            <div className="frame"><div className="scr"><i /><i /><i /><em>Coming soon</em></div></div>
            <p>{t}<span>{s}</span></p>
          </div>
        ))}
      </Rv>
    </div></section>
  );
}

// ---------- download ----------
const GUIDE = [
  ["Download", <>Tap <b>Download for Android</b>. If the browser warns about the file type, tap <b>Download anyway</b>. That appears for every .apk file.</>],
  ["Open the file", <>Open it from <b>Files, then Downloads</b>. If asked, tap <b>Settings</b> and switch on <b>Allow from this source</b>. Only once.</>],
  ["Install", <>Tap <b>Install</b>. If Play Protect says "App blocked", tap <b>More details</b>, then <b>Install anyway</b>.</>],
  ["Connect", <>Open MOVE IT on both devices. On the laptop choose Receive, then Android phone or tablet, and scan the QR code with the phone.</>],
];
export function DownloadSection({ apk }) {
  const meta = [apk.version ? "Version " + apk.version : null, fmtMB(apk.size), apk.built ? "Updated " + apk.built : null, "Android 7.0 or newer"].filter(Boolean);
  return (
    <section id="download"><div className="wrap">
      <Rv className="dl">
        <div className="dl-top">
          <img src="logo.png" alt="MOVE IT" width="84" height="84" />
          <div>
            <h2>Ready to move everything?</h2>
            <p className="sub">Get MOVE IT on your Android device. Free, no account.</p>
            <ul className="meta">{meta.map((m) => <li key={m}>{m}</li>)}</ul>
          </div>
          <a className="btn primary dl-link" href={apk.url} download><I.Download />Download for Android</a>
        </div>
        <ol className="guide">
          {GUIDE.map(([t, p], i) => <li key={t}><b><span>{i + 1}</span>{t}</b><p>{p}</p></li>)}
        </ol>
        <p className="note" dangerouslySetInnerHTML={{ __html: "<b>Samsung phone?</b>" + SAMSUNG_NOTE }} />
      </Rv>
    </div></section>
  );
}

// ---------- privacy ----------
const PRIV = [["No account", "Nothing to sign up for. No ads."], ["Direct between your devices", "Files do not go through a server or the cloud."], ["You approve incoming files", "A receiving phone asks you to accept or reject first."], ["Optional permissions", "Each permission can be refused on its own."]];
export function Privacy() {
  return (
    <section className="alt"><div className="wrap">
      <Head eyebrow="Privacy" title="Your files. Your devices. Your control." sub="How MOVE IT handles your data." />
      <div className="priv">
        {PRIV.map(([t, p], i) => <Rv key={t} className="p" delay={i * 70}><I.Check className="ok" /><div><b>{t}</b><span>{p}</span></div></Rv>)}
      </div>
      <Rv as="p" className="note wide" dangerouslySetInnerHTML={{ __html: PRIVACY_NOTE }} />
    </div></section>
  );
}

// ---------- FAQ (text kept from the old site) ----------
export function Faq({ apk }) {
  const sha = apk.sha256 || (apk.failed ? "not available yet" : "loading…");
  return (
    <section id="faq"><div className="wrap">
      <Head eyebrow="FAQ" title="Frequently asked questions" />
      <div className="faq">
        {FAQ.map((f) => (
          <details key={f.q}>
            <summary dangerouslySetInnerHTML={{ __html: f.q }} />
            <div className="a" dangerouslySetInnerHTML={{ __html: f.a.replace("{{SHA}}", sha) }} />
          </details>
        ))}
      </div>
    </div></section>
  );
}

export function Footer() {
  return (
    <footer><div className="wrap">
      <div className="foot">
        <div><a className="brand" href="#home"><img src="logo.png" alt="" width="30" height="30" />MOVE IT</a><p>Move files between Android and Windows, and between two Android phones. Direct, with no account.</p></div>
        <ul>
          <li><a href="#home">Home</a></li><li><a href="#features">Features</a></li><li><a href="#download">Download</a></li><li><a href="#faq">FAQ</a></li>
          <li><a href="privacy.html">Privacy Policy</a></li>
          <li><a href="https://github.com/Aryangupta-builds/Move-it/issues">Contact and support</a></li>
          <li><a href="https://github.com/Aryangupta-builds/Move-it">GitHub</a></li>
        </ul>
      </div>
      <div className="copy">&copy; 2026 MOVE IT. All rights reserved. Made by Aryan Gupta.</div>
    </div></footer>
  );
}
