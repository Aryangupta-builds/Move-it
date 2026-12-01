import { RELEASES_URL, useReveal, fmtMB } from "../hooks.js";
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
  { id: "pc-pc", title: "PC to PC Migration", text: "Move files, folders and supported data from your old Windows laptop to your new one over your own Wi-Fi. MOVE IT scans first, you choose what to move, and nothing on the old laptop is deleted.", art: <><Laptop x={8} y={36} /><Arrow x1={176} x2={224} y={80} /><Laptop x={232} y={36} /></> },
  { id: "phone-pc", title: "Phone to PC", text: "Send photos, videos, documents and other files from your Android phone to your Windows laptop. Pair with a QR code, pick your files and watch the progress.", art: <><Phone x={30} y={26} /><Arrow x1={118} x2={226} y={80} /><Laptop x={250} y={36} /></> },
  { id: "pc-phone", title: "PC to Phone", text: "Receive files and whole folders from your Windows laptop on your Android phone. The phone always asks you to accept before anything arrives.", art: <><Laptop x={20} y={36} /><Arrow x1={190} x2={298} y={80} /><Phone x={322} y={26} /></> },
  { id: "phone-phone", title: "Phone to Phone", text: "Share files between two Android phones, or move photos, contacts, call history, calendar and apps to a new phone. Both phones show a 4-digit code to compare.", art: <><Phone x={70} y={26} /><Arrow x1={152} x2={256} y={80} /><Phone x={280} y={26} /></> },
];

// ---------- the origin story: why this app exists ----------
const STORY = [
  { t: "The situation", p: "We were getting a new laptop. The old one held years of files, photos and half-finished projects. The plan was simple: move all of it to the new one, in one click." },
  { t: "The search", p: "We looked for an app that does exactly that. We found apps that do part of it, apps that want an account first, and apps that want you to read a long manual. We did not find one that did the whole job." },
  { t: "The questionable decision", p: "Our programming background: C, C++ and a little HTML. Not exactly \u201cbuild a Windows and Android migration app\u201d. So we did what any reasonable beginner would do: we asked ChatGPT and Claude." },
  { t: "The result", p: "A long list of red error lines later, MOVE IT exists. It moves your data directly between your own devices, with no cloud in between." },
];

export function Story() {
  return (
    <section id="story"><div className="wrap">
      <Head eyebrow="Why this exists" title="Built because nothing else did. By a beginner. With two chatbots." sub="A short, honest and slightly embarrassing origin story." />
      <ol className="story">
        {STORY.map((x, i) => (
          <Rv as="li" key={x.t} className="story-i" delay={i * 70}><span className="story-n">{i + 1}</span><div><h3>{x.t}</h3><p>{x.p}</p></div></Rv>
        ))}
      </ol>
      <Rv className="built">
        <h3>Who built this?</h3>
        <div className="built-row">
          <div className="who"><img src="claude-logo.svg" alt="Claude logo" width="44" height="44" /><div><b>Claude</b><span>Turned &ldquo;we want this&rdquo; into code, and explained the parts we did not get.</span></div></div>
          <div className="who"><img src="chatgpt-logo.svg" alt="ChatGPT logo" width="44" height="44" /><div><b>ChatGPT</b><span>Got us started and survived a lot of beginner questions.</span></div></div>
          <div className="who"><span className="human" aria-hidden="true">&lt;/&gt;</span><div><b>One human</b><span>Knows C, C++ and a little HTML. Has strong opinions about moving to a new laptop.</span></div></div>
        </div>
        <p className="vibe"><b>Vibe coding</b> means telling an AI what you want and then checking whether it worked. We did a lot of the second part.</p>
        <p className="vibe">Is it perfect? No. A lot of the code was written with AI help, so bugs are possible. Found one? <a href="https://github.com/Aryangupta-builds/Move-it/issues">Tell us on GitHub</a> and we will ask the chatbots to fix it.</p>
        <p className="tm">Claude is a trademark of Anthropic. ChatGPT and OpenAI are trademarks of OpenAI. MOVE IT is an independent project, not affiliated with or endorsed by either company. The logos are shown only to say which tools were used.</p>
      </Rv>
    </div></section>
  );
}

export function Transfer() {
  return (
    <section id="transfer"><div className="wrap">
      <Head eyebrow="Transfer" title="Every direction. Zero WhatsApp-to-self." sub="Four ways to move your data, with the same simple steps on each. Yes, we checked." />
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
  [I.Link, "Connect your devices", "Scan a QR code or type the 6-digit pairing code, over Wi-Fi or a USB cable. No address to type."],
  [I.Select, "Select what you want to move", "Choose files, folders or supported data. You see the size before anything starts."],
  [I.Play, "Transfer your data", "Follow the live progress. The receiving device keeps what arrives and never overwrites existing files."],
];
export function How() {
  return (
    <section id="how" className="alt"><div className="wrap">
      <Head eyebrow="How it works" title="Three steps. Even we managed it." />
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
  [I.Bolt, "Large file transfer", "Big files are sent in parts at the same time, and what arrives is checked, so a large video does not have to be one fragile transfer."],
  [I.Folder, "Folder transfer", "Send whole folders and keep their structure. A file that already exists gets a new name instead of being replaced."],
  [I.Lock, "Secure local transfers", "Files go directly between your devices on your own network, with no cloud. Between MOVE IT apps they are encrypted where both sides support it."],
  [I.Select, "Smart migration", "Scan the old laptop or phone first, see which apps have a Windows version, and choose what to move before anything starts."],
  [I.History, "Backup and restore", "Back up chosen files, check the backup, and restore later with every file verified."],
  [I.Link, "Folder synchronization", "Optional and off by default. Keep two folders in step; deletions go to a review list first and are never erased straight away."],
];
export function Features() {
  return (
    <section id="features"><div className="wrap">
      <Head eyebrow="Features" title="What matters, minus the fluff." />
      <div className="feats">
        {FEATS.map(([Ic, t, p], i) => (
          <Rv key={t} className="feat" delay={(i % 4) * 70}><Ic className="ico" /><div><h3>{t}</h3><p>{p}</p></div></Rv>
        ))}
      </div>
    </div></section>
  );
}

// ---------- showcase: drawn illustrations of the app screens (not photographs of the app, and labelled as such) ----------
const Bar = ({ w = "100%", on }) => <i className={"mk-bar" + (on ? " on" : "")} style={{ width: w }} />;
const Row = ({ on, a = "62%", b = "36%" }) => <div className="mk-row"><span className={"mk-dot" + (on ? " on" : "")} /><div><Bar w={a} /><Bar w={b} /></div></div>;
const MOCK = {
  "Home": () => <><h4>Transfer your data</h4><div className="mk-card"><b>Send</b><small>Send data from this phone</small></div><div className="mk-card"><b>Receive</b><small>Receive data on this phone</small></div></>,
  "Phone to PC": () => <><h4>Choose what to send</h4><Row on /><Row on a="54%" /><Row a="70%" /><Row a="48%" /><div className="mk-btn">Send</div></>,
  "PC to Phone": () => <><h4>Incoming files</h4><div className="mk-card"><b>Windows laptop</b><small>wants to send you files</small></div><div className="mk-prog"><i style={{ width: "100%" }} /></div><div className="mk-btn">Accept</div></>,
  "Phone to Phone": () => <><h4>Send or receive</h4><div className="mk-card"><b>To another phone</b><small>Same Wi-Fi or hotspot</small></div><div className="mk-card"><b>From another phone</b><small>Show a code to scan</small></div></>,
  "Pairing": () => <><h4>Connect</h4><div className="mk-qr" aria-hidden="true">{Array.from({ length: 25 }, (_, i) => <u key={i} className={[0, 2, 4, 6, 10, 12, 14, 18, 20, 22, 24, 8, 16].includes(i) ? "on" : ""} />)}</div><small>Scan the QR code or type the six-digit code</small></>,
  "Progress": () => <><h4>Sending</h4><div className="mk-prog"><i style={{ width: "64%" }} /></div><Bar w="70%" /><Bar w="44%" /><div className="mk-stats"><span>Speed</span><span>Average</span><span>Time left</span></div></>,
};
const SHOTS = [
  ["Home", "Three ways to transfer"],
  ["Phone to PC", "Choose files and send"],
  ["PC to Phone", "Accept incoming files"],
  ["Phone to Phone", "Send and receive"],
  ["Pairing", "QR code or address"],
  ["Progress", "Live speed and files"],
];
export function Showcase() {
  return (
    <section id="showcase" className="alt"><div className="wrap">
      <Head eyebrow="The app" title="See how MOVE IT works." sub="These are drawings of the main screens, not photographs of the app. Real screenshots will replace them." />
      <Rv className="shots" role="list" aria-label="Drawings of the app screens">
        {SHOTS.map(([t, s]) => {
          const M = MOCK[t];
          return (
            <div className="shot" role="listitem" key={t}>
              <div className="frame" aria-hidden="true"><div className="scr mk">{M && <M />}</div></div>
              <p>{t}<span>{s}</span></p>
            </div>
          );
        })}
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
            <p className="sub">Get MOVE IT for Windows and the Android Companion. Free, no account.</p>
            <ul className="meta">{meta.map((m) => <li key={m}>{m}</li>)}</ul>
          </div>
          <a className="btn primary dl-link" href={apk.url} download><I.Download />Download for Android</a>
        </div>
        <div className="dl-win">
          <div><h3>MOVE IT for Windows</h3><p>Windows 10 (version 1809) or newer, 64-bit. The installer and the release notes are on the latest release page.</p></div>
          <div className="btns"><a className="btn primary sm" href={RELEASES_URL}><I.Download />Download for Windows</a><a className="btn ghost sm" href={RELEASES_URL}>Release notes</a></div>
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
const PRIV = [["Local network transfer", "Files go directly between your devices. They do not pass through a MOVE IT server."], ["No mandatory cloud account", "Nothing to sign up for. No ads."], ["Encryption where supported", "Transfers between MOVE IT apps are encrypted. The app tells you when an older version cannot do it."], ["Source files remain untouched", "MOVE IT copies. It never deletes or changes what is on the sending device."], ["No automatic overwriting", "A file that already exists is kept; the new one gets another name."], ["Credentials and sessions are excluded", "Passwords, sign-ins and browser sessions are never copied."]];
export function Privacy() {
  return (
    <section className="alt"><div className="wrap">
      <Head eyebrow="Privacy" title="Your files. Your devices. Nobody else invited." sub="Boring on purpose: your data goes from one of your devices to another, and nowhere else." />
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
      <Head eyebrow="FAQ" title="Questions people actually ask" />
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
        <div><a className="brand" href="#home"><img src="logo.png" alt="" width="30" height="30" />MOVE IT</a><p>Move files and supported data between Windows PCs, Android phones and tablets. Direct, with no account.</p></div>
        <ul>
          <li><a href="#home">Home</a></li><li><a href="#features">Features</a></li><li><a href="#download">Download</a></li><li><a href="#faq">FAQ</a></li>
          <li><a href="privacy.html">Privacy Policy</a></li>
          <li><a href="https://github.com/Aryangupta-builds/Move-it/issues">Contact and support</a></li>
          <li><a href="https://github.com/Aryangupta-builds/Move-it">GitHub</a></li>
        </ul>
      </div>
      <div className="copy">&copy; 2026 MOVE IT. Made by Aryan Gupta, with enthusiastic help from ChatGPT and Claude. Claude is a trademark of Anthropic; ChatGPT is a trademark of OpenAI. Not affiliated.</div>
    </div></footer>
  );
}
