import { Component, Suspense, lazy } from "react";
import { Download } from "./Icons.jsx";
import { prefersReducedMotion, useVisible, webglOk, RELEASES_URL } from "../hooks.js";

const Scene3D = lazy(() => import("./Scene3D.jsx"));

// if the 3D scene crashes (no WebGL, blocked canvas, low-power browser) show the flat picture instead of a blank page
class SafeScene extends Component {
  constructor(p) { super(p); this.state = { bad: false }; }
  static getDerivedStateFromError() { return { bad: true }; }
  componentDidCatch(e) { console.error("3D scene failed:", e); }
  render() { return this.state.bad ? this.props.fallback : this.props.children; }
}

// shown when WebGL is not available (or while the 3D code loads)
function Flat() {
  return (
    <svg viewBox="0 0 640 400" className="flat" role="img" aria-label="Phone, laptop and phone connected">
      <rect x="40" y="170" width="90" height="170" rx="16" fill="#202329" stroke="#343840" strokeWidth="2" />
      <rect x="220" y="110" width="200" height="130" rx="10" fill="#202329" stroke="#343840" strokeWidth="2" />
      <path d="M196 250h248l-14 18H210z" fill="#181A1F" stroke="#343840" strokeWidth="2" />
      <rect x="510" y="60" width="90" height="170" rx="16" fill="#202329" stroke="#343840" strokeWidth="2" />
      <path d="M134 250C175 250 175 190 216 190M424 180C470 180 470 120 506 120" fill="none" stroke="#4388FF" strokeWidth="3" strokeLinecap="round" strokeDasharray="6 8" className="dash" />
    </svg>
  );
}

export default function Hero({ apk }) {
  const [ref, visible] = useVisible();
  const gl = typeof document !== "undefined" && webglOk();
  const animate = visible && !prefersReducedMotion();
  return (
    <header className="hero" id="home">
      <div className="wrap hero-grid">
        <div className="hero-copy">
          <span className="eyebrow">MOVE IT &middot; made by a beginner and two chatbots</span>
          <h1>Your data. Your devices. One seamless move.</h1>
          <p className="lead">Move files and supported data between Windows PCs, Android phones, and tablets — privately and directly.</p>
          <div className="btns">
            <a className="btn primary" href={RELEASES_URL}><Download />Download for Windows</a>
            <a className="btn ghost dl-link" href={apk.url} download>Get Android Companion</a>
          </div>
          <p className="aside">Yes, ChatGPT and Claude helped. A lot. <a href="#story">Read the confession.</a></p>
          <ul className="facts"><li>No account needed</li><li>Direct, over your own Wi-Fi or USB</li><li>Your source files stay untouched</li></ul>
        </div>
        <div className="hero-stage" ref={ref}>
          {gl ? <SafeScene fallback={<Flat />}><Suspense fallback={<Flat />}><Scene3D animate={animate} /></Suspense></SafeScene> : <Flat />}
        </div>
      </div>
    </header>
  );
}
