import { useReveal, RELEASES_URL } from "../hooks.js";
import { FAQ_GROUPS, STORY, FEATURES, HOW, CTA, FOOT, ISSUES, EMAIL, GH } from "../content.js";
import * as I from "./Icons.jsx";
import { WinBtn, AndBtn } from "./Dl.jsx";

// five accents, handed out in turn: blue, violet, green, amber, rose (colours live in styles.css)
const ACC = ["blue", "violet", "green", "amber", "rose"];
const ac = (i) => " a-" + ACC[i % ACC.length];

function Rv({ as: T = "div", className = "", children, ...p }) {
  const ref = useReveal();
  return <T ref={ref} className={"rv " + className} {...p}>{children}</T>;
}

function Head({ label, title, lead }) {
  return (
    <Rv className="head">
      <span className="eyebrow">{label}</span>
      <h2>{title}</h2>
      {lead && <p className="lead2">{lead}</p>}
    </Rv>
  );
}

// 2. THE STORY BEHIND MOVE IT: three short stages
export function Story() {
  return (
    <section id="story" className="alt"><div className="wrap">
      <Head label={STORY.label} title={STORY.title} lead={STORY.lead} />
      <ol className="steps story">
        {STORY.stages.map((s, i) => (
          <Rv as="li" key={s.title} className={"step" + ac(i)}>
            <h3>{s.title}</h3>
            {s.p.map((t) => <p key={t}>{t}</p>)}
            {s.quote && <p className="strong">{s.quote}</p>}
          </Rv>
        ))}
      </ol>
    </div></section>
  );
}

// 3. EVERYTHING MOVE IT CAN DO: four groups, key features visible, the rest inside an expandable part of each card
export function Features() {
  return (
    <section id="features"><div className="wrap">
      <Head label={FEATURES.label} title={FEATURES.title} lead={FEATURES.lead} />
      <div className="xgrid duo">
        {FEATURES.groups.map((g, i) => {
          const Ic = I[g.icon];
          return (
            <Rv key={g.title} className={"xfeat" + ac(i)}>
              <div className="xtop"><Ic className="ico" /><span className="tag">{g.tag}</span></div>
              <h3>{g.title}</h3>
              <ul className="flist">{g.main.map(([t, p]) => <li key={t}><strong>{t}</strong><span>{p}</span></li>)}</ul>
              {g.more.length > 0 && (
                <details className="fmore">
                  <summary>{g.more.length} more in this group</summary>
                  <ul className="flist">{g.more.map(([t, p]) => <li key={t}><strong>{t}</strong><span>{p}</span></li>)}</ul>
                  {g.chips && (
                    <>
                      <h4 className="mini">{g.chipsTitle}</h4>
                      <ul className="move-chips">{g.chips.map((m, k) => <li key={m} className={ac(k).trim()}>{m}</li>)}</ul>
                    </>
                  )}
                </details>
              )}
            </Rv>
          );
        })}
      </div>
    </div></section>
  );
}

// 4. HOW IT WORKS
export function How() {
  return (
    <section id="how"><div className="wrap">
      <Head label={HOW.label} title={HOW.title} />
      <ol className="steps">
        {HOW.steps.map(([ic, t, p], i) => {
          const Ic = I[ic];
          return <Rv as="li" key={t} className={"step" + ac(i)}><span className="num">0{i + 1}</span><Ic className="ico" /><h3>{t}</h3><p>{p}</p></Rv>;
        })}
      </ol>
      <Rv as="p" className="strong after-steps">{HOW.end}</Rv>
    </div></section>
  );
}

// 5. FAQ: 8 questions in 4 expandable groups (anchor #faq)
export function Faq({ apk }) {
  const sha = apk.sha256 || (apk.failed ? "not available yet" : "loading\u2026");
  return (
    <section id="faq"><div className="wrap">
      <Head label="Questions" title="Questions people actually ask" />
      <div className="faq">
        {FAQ_GROUPS.map((g) => (
          <details key={g.name} className="faqcat">
            <summary><span>{g.name}<small>{g.items.length} questions</small></span></summary>
            <div className="qs">
              {g.items.map((f) => (
                <details key={f.q}>
                  <summary dangerouslySetInnerHTML={{ __html: f.q }} />
                  <div className="a" dangerouslySetInnerHTML={{ __html: f.a.replace("{{SHA}}", sha) }} />
                </details>
              ))}
            </div>
          </details>
        ))}
      </div>
    </div></section>
  );
}

// 6. FINAL DOWNLOAD: short call to action, both downloads, supported platforms
export function FinalCta({ apk }) {
  return (
    <section id="download"><div className="wrap">
      <Rv className="cta-box">
        <div className="cta-top solo">
          <div className="cta-copy">
            <span className="eyebrow">{CTA.label}</span>
            <h2>{CTA.title}</h2>
            <p className="lead2">{CTA.body}</p>
            <div className="btns">
              <WinBtn />
              <AndBtn apk={apk} cls="outline" label={"Android companion" + (apk.version ? " " + apk.version : "")} />
            </div>
            <p className="cta-req">{CTA.req} &middot; <a href={RELEASES_URL}>All releases</a></p>
          </div>
        </div>
        <ul className="cta-trust">
          {CTA.trust.map(([ic, t], i) => { const Ic = I[ic]; return <li key={t} className={ac(i).trim()}><Ic />{t}</li>; })}
        </ul>
        <p className="cta-small">{CTA.small}</p>
      </Rv>
    </div></section>
  );
}

// 7. FOOTER
export function Footer() {
  return (
    <footer><div className="wrap">
      <div className="foot">
        <div className="foot-brand"><a className="brand" href="#home"><img src="logo.png" alt="" width="28" height="28" />Move It</a><p>{FOOT.tag}</p></div>
        <nav aria-label="Explore"><h4>Explore</h4><ul><li><a href="#story">About</a></li><li><a href="#features">Features</a></li><li><a href="#how">How It Works</a></li></ul></nav>
        <nav aria-label="Support"><h4>Support</h4><ul><li><a href="#faq">FAQ</a></li><li><a href={ISSUES}>Help &amp; contact</a></li><li><a href={"mailto:" + EMAIL}>{EMAIL}</a></li></ul></nav>
        <nav aria-label="Legal"><h4>Legal</h4><ul><li><a href="privacy.html">Privacy Policy</a></li><li><a href="terms.html">Terms of Use</a></li><li><a href={GH}>GitHub</a></li></ul></nav>
      </div>
      <p className="last">{FOOT.last}</p>
      <div className="copy">&copy; 2026 Move It. All rights reserved. Claude is a trademark of Anthropic; ChatGPT is a trademark of OpenAI. Move It is an independent project, not affiliated with or endorsed by either company.</div>
    </div></footer>
  );
}
