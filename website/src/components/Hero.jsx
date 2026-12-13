import { HERO } from "../content.js";
import { DownloadButtons } from "./Dl.jsx";

export default function Hero({ os, apk }) {
  return (
    <header className="hero" id="home"><div className="wrap">
      <div className="intro">
        <p className="muted">{HERO.eyebrow}</p>
        <h1>{HERO.title[0]}<br />{HERO.title[1]}</h1>
        <p className="lead">{HERO.lead}</p>
        <div className="btns"><DownloadButtons os={os} apk={apk} /></div>
        {os !== "other" && <p className="muted other-os"><a href="#download">{os === "android" ? "Using a Windows PC? Get Move It for Windows" : "Want it on your phone too? Get the Android app"}</a></p>}
        <p className="muted">{HERO.req}</p>
      </div>
      {/* one figure per device: laptop in the middle, tablet on its left and phone on its right */}
      <div className="devices">
        <figure className="laptop">
          <div className="lid">
            {["light", "dark"].map((t) => <img key={t} className={"shot-" + t} src={`screens/home-${t}.webp`} width="1366" height="764" alt="Move It home screen on a Windows laptop, with Send and Receive cards" />)}
          </div>
          <div className="deck" aria-hidden="true" />
        </figure>
        <figure className="tablet">
          {["light", "dark"].map((t) => <img key={t} className={"shot-" + t} src={`screens/tablet-${t}.webp`} width="1200" height="749" alt="Move It home screen on an Android tablet" />)}
        </figure>
        <figure className="phone">
          {["light", "dark"].map((t) => <img key={t} className={"shot-" + t} src={`screens/phone-${t}.webp`} width="540" height="1085" alt="Move It home screen on an Android phone" />)}
        </figure>
      </div>
      <ul className="routes">{HERO.routes.map((r) => <li key={r}>{r}</li>)}</ul>
    </div></header>
  );
}
