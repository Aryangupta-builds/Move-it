import { Suspense, lazy } from "react";
import { Download } from "./Icons.jsx";
import { prefersReducedMotion, useVisible, webglOk } from "../hooks.js";

const Scene3D = lazy(() => import("./Scene3D.jsx"));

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
          <span className="eyebrow">MOVE IT</span>
          <h1>Everything Moves. Simply.</h1>
          <p className="lead">Move files between your Android phone and your Windows laptop, or from one Android phone to another. Direct over your Wi-Fi or a USB cable, with no account and no cloud in between.</p>
          <div className="btns">
            <a className="btn primary dl-link" href={apk.url} download><Download />Download for Android</a>
            <a className="btn ghost" href="#transfer">Explore MOVE IT</a>
          </div>
          <ul className="facts"><li>No sign-up</li><li>Device to device</li><li>Wi-Fi or USB cable</li></ul>
        </div>
        <div className="hero-stage" ref={ref}>
          {gl ? <Suspense fallback={<Flat />}><Scene3D animate={animate} /></Suspense> : <Flat />}
        </div>
      </div>
    </header>
  );
}
