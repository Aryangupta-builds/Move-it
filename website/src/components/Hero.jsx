import { Download } from "./Icons.jsx";
import { RELEASES_URL } from "../hooks.js";

const FILES = [["IMG_2041.jpg", "4.2 MB", 100], ["Holiday-video.mp4", "312 MB", 64], ["Resume.pdf", "880 KB", 8]];

// A drawing of the app (not a screenshot): a phone sending files to a Windows PC.
function Panel() {
  return (
    <div className="panel" role="img" aria-label="Drawing of MOVE IT sending three files from an Android phone to a Windows PC">
      <div className="p-top"><i /><i /><i /><span>MOVE IT</span></div>
      <div className="p-route">
        <div><b>Android phone</b><small>Sending</small></div>
        <span className="p-arrow" aria-hidden="true">&rarr;</span>
        <div><b>Windows PC</b><small>Receiving</small></div>
      </div>
      <ul className="p-files">
        {FILES.map(([n, s, p], i) => (
          <li key={n}>
            <div><span>{n}</span><small>{p === 100 ? "Done" : s}</small></div>
            <em><u className={i === 1 ? "live" : ""} style={{ width: p + "%" }} /></em>
          </li>
        ))}
      </ul>
      <div className="p-foot"><span>Direct over Wi-Fi</span><span>2 of 3 files</span></div>
    </div>
  );
}

export default function Hero({ apk }) {
  return (
    <header className="hero" id="home">
      <div className="wrap hero-grid">
        <div className="hero-copy">
          <span className="eyebrow">Free &middot; Windows and Android</span>
          <h1>Move files between your phone and your PC.</h1>
          <p className="lead">Direct over your Wi-Fi or a USB cable. No account, no cloud, no cable drivers.</p>
          <div className="btns">
            <a className="btn primary" href={RELEASES_URL}><Download />Download for Windows</a>
            <a className="btn ghost dl-link" href={apk.url} download>Get the Android app</a>
          </div>
          <ul className="facts"><li>No account needed</li><li>Your source files stay untouched</li></ul>
          <p className="aside">Built with a lot of help from ChatGPT and Claude. <a href="#story">Here&rsquo;s the story.</a></p>
        </div>
        <div className="hero-stage"><Panel /></div>
      </div>
    </header>
  );
}
