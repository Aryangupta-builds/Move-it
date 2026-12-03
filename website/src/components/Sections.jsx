import { useReveal } from "../hooks.js";
import { FAQ, STORY, PROBLEM, PLANB, VIBE, JOURNEY, GROWTH, INTRO, MORE, HOW, REALITY, CTA, IOS, FOOT, ISSUES, GH } from "../content.js";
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

// 2. THE STORY BEGINS
export function Story() {
  return (
    <section id="story"><div className="wrap">
      <Head label={STORY.label} title={STORY.title} lead={STORY.punch} />
      <div className="two">
        <Rv className="prose">
          <p>{STORY.intro}</p>
          <ul className="chips" aria-label="What I wanted to move">{STORY.things.map((t) => <li key={t}>{t}</li>)}</ul>
          <p>{STORY.think}</p>
        </Rv>
        <Rv className="prose">
          <ol className="plan" aria-label="The plan">{STORY.plan.map((t) => <li key={t}>{t}</li>)}</ol>
          <p>{STORY.but}</p>
          <p className="strong">{STORY.end}</p>
        </Rv>
      </div>
    </div></section>
  );
}

// 3. THE PROBLEM
export function Problem() {
  return (
    <section id="problem" className="alt"><div className="wrap">
      <Head label={PROBLEM.label} title={PROBLEM.title} />
      <div className="two">
        <Rv as="ul" className="nots">
          {PROBLEM.nots.map((t) => <li key={t}><I.Cross className="x" />{t}</li>)}
        </Rv>
        <Rv className="prose">
          <p>{PROBLEM.want}</p>
          <p className="quote">{PROBLEM.quote}</p>
          <p>{PROBLEM.how}</p>
          <p className="strong">{PROBLEM.end}</p>
        </Rv>
      </div>
    </div></section>
  );
}

// 4. THE PLOT TWIST
export function PlanB() {
  return (
    <section id="planb"><div className="wrap">
      <Rv className="twist">
        <span className="eyebrow">{PLANB.label}</span>
        <h2>{PLANB.title}</h2>
        <p className="lead2">{PLANB.lead}</p>
        <div className="twist-rows">
          <p>{PLANB.a}</p><p>{PLANB.b}</p><p className="strong">{PLANB.c}</p>
        </div>
      </Rv>
    </div></section>
  );
}

// 5. THE VIBE CODING CONFESSION
export function Vibe() {
  return (
    <section id="vibe" className="alt"><div className="wrap">
      <Head label={VIBE.label} title={VIBE.title} lead={VIBE.yes} />
      <div className="two">
        <Rv className="prose">
          <p>{VIBE.me}</p>
          <ul className="said">{VIBE.said.map((t) => <li key={t}>{t}</li>)}</ul>
          <p>{VIBE.then}</p>
          <p className="strong">{VIBE.flex}</p>
        </Rv>
        <Rv className="ba">
          <figure><figcaption>The Before</figcaption><blockquote>{VIBE.before}</blockquote></figure>
          <figure className="after"><figcaption>The After</figcaption><blockquote>{VIBE.after}</blockquote></figure>
          <p className="strong">{VIBE.end}</p>
        </Rv>
      </div>
    </div></section>
  );
}

// 6. THE DEVELOPMENT JOURNEY
export function Journey() {
  return (
    <section id="journey"><div className="wrap">
      <Head label={JOURNEY.label} title={JOURNEY.title} />
      <ol className="tl">
        {JOURNEY.steps.map((s) => (
          <Rv as="li" key={s.n} className="tl-i">
            <span className="tl-n">{s.n}</span>
            <div>
              <h3>{s.t}</h3>
              {s.p.map((t) => <p key={t}>{t}</p>)}
              {s.logos && (
                <div className="logos">
                  <span><img src="claude-logo.png" alt="Claude logo" width="28" height="28" />Claude</span>
                  <span><img src="chatgpt-logo.png" alt="ChatGPT logo" width="28" height="28" />ChatGPT</span>
                </div>
              )}
            </div>
          </Rv>
        ))}
      </ol>
    </div></section>
  );
}

// 6b. THE APP GREW: from a transfer tool to the whole new-laptop checklist
export function Growth() {
  return (
    <section id="growth" className="alt"><div className="wrap">
      <Head label={GROWTH.label} title={GROWTH.title} lead={GROWTH.lead} />
      <div className="xgrid four">
        {GROWTH.steps.map(([ic, tag, t, p], i) => {
          const Ic = I[ic];
          return <Rv key={t} className={"xfeat" + ac(i)}><div className="xtop"><Ic className="ico" /><span className="tag">{tag}</span></div><h3>{t}</h3><p>{p}</p></Rv>;
        })}
      </div>
      <Rv className="growth-end">
        <p>{GROWTH.punch}</p>
        <p className="strong">{GROWTH.end}</p>
      </Rv>
    </div></section>
  );
}

// 7. INTRODUCING MOVE IT
export function Intro() {
  return (
    <section id="features" className="alt"><div className="wrap">
      <Head label={INTRO.label} title={INTRO.title} lead={INTRO.lead} />
      <Rv as="p" className="body-md wide">{INTRO.body}</Rv>
      <h3 className="keys">{INTRO.keyLabel}</h3>
      <div className="feats">
        {INTRO.features.map(([ic, t, p], i) => {
          const Ic = I[ic];
          return <Rv key={t} className={"feat" + ac(i)}><Ic className="ico" /><h3>{t}</h3><p>{p}</p></Rv>;
        })}
      </div>
      <div className="more">
        <Head label={MORE.label} title={MORE.title} lead={MORE.lead} />
        <div className="xgrid">
          {MORE.items.map(([ic, tag, t, p], i) => {
            const Ic = I[ic];
            return <Rv key={t} className={"xfeat" + ac(i)}><div className="xtop"><Ic className="ico" /><span className="tag">{tag}</span></div><h3>{t}</h3><p>{p}</p></Rv>;
          })}
        </div>
      </div>
    </div></section>
  );
}

// 8. HOW IT WORKS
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

// 9. A LITTLE REALITY CHECK
export function Reality() {
  return (
    <section id="reality" className="alt"><div className="wrap">
      <Rv className="center">
        <span className="eyebrow">{REALITY.label}</span>
        <h2>{REALITY.title}</h2>
        <p className="lead2">{REALITY.body}</p>
        <p>{REALITY.a}</p>
        <p className="strong">{REALITY.b}</p>
      </Rv>
    </div></section>
  );
}

// FAQ (kept from the old site; anchor #faq)
export function Faq({ apk }) {
  const sha = apk.sha256 || (apk.failed ? "not available yet" : "loading\u2026");
  return (
    <section id="faq"><div className="wrap">
      <Head label="Questions" title="Questions people actually ask" />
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

// 10. FINAL CALL TO ACTION: "it moves anything" - every direction it can move, what it moves, then the download buttons
export function FinalCta({ apk }) {
  return (
    <section id="download"><div className="wrap">
      <Rv className="cta-box">
        <div className="cta-top">
          <div className="cta-copy">
            <span className="eyebrow">{CTA.label}</span>
            <h2>{CTA.title}</h2>
            <p className="lead2">{CTA.body}</p>
            <div className="btns">
              <WinBtn />
              <AndBtn apk={apk} cls="outline" label={"Android companion" + (apk.version ? " " + apk.version : "")} />
            </div>
            <p className="cta-req">{CTA.req}</p>
            <p className="ios-note">{IOS.note}</p>
          </div>
          <div className="routes-box">
            <h3 className="mini">{CTA.routesTitle}</h3>
            <ul className="cta-routes">
              {CTA.routes.map(([a, b, t, p], i) => {
                const A = I[a], B = I[b];
                return (
                  <li key={t} className={"croute" + ac(i)} style={{ "--d": (i * 0.35) + "s" }}>
                    <div className="cr-pair" aria-hidden="true"><span className="cr-node"><A /></span><span className="cr-path"><i /></span><span className="cr-node"><B /></span></div>
                    <strong>{t}</strong>
                    <span>{p}</span>
                  </li>
                );
              })}
            </ul>
          </div>
        </div>
        <div className="cta-moves">
          <h3 className="mini">{CTA.movesTitle}</h3>
          <ul className="move-chips">{CTA.moves.map((m, i) => <li key={m} className={ac(i).trim()}>{m}</li>)}</ul>
        </div>
        <ul className="cta-trust">
          {CTA.trust.map(([ic, t], i) => { const Ic = I[ic]; return <li key={t} className={ac(i).trim()}><Ic />{t}</li>; })}
        </ul>
        <p className="cta-small">{CTA.small}</p>
      </Rv>
    </div></section>
  );
}

// 11. FOOTER
export function Footer() {
  return (
    <footer><div className="wrap">
      <div className="foot">
        <div className="foot-brand"><a className="brand" href="#home"><img src="logo.png" alt="" width="28" height="28" />MOVE IT</a><p>{FOOT.tag}</p></div>
        <nav aria-label="Explore"><h4>Explore</h4><ul><li><a href="#home">Home</a></li><li><a href="#features">Features</a></li><li><a href="#how">How It Works</a></li><li><a href="#story">My Story</a></li></ul></nav>
        <nav aria-label="Support"><h4>Support</h4><ul><li><a href={ISSUES}>Help</a></li><li><a href={ISSUES}>Contact</a></li><li><a href="#faq">FAQ</a></li></ul></nav>
        <nav aria-label="Legal"><h4>Legal</h4><ul><li><a href="privacy.html">Privacy Policy</a></li><li><a href="terms.html">Terms of Use</a></li><li><a href={GH}>GitHub</a></li></ul></nav>
      </div>
      <p className="last">{FOOT.last}</p>
      <div className="copy">&copy; 2026 MOVE IT. All rights reserved. Claude is a trademark of Anthropic; ChatGPT is a trademark of OpenAI. MOVE IT is an independent project, not affiliated with or endorsed by either company.</div>
    </div></footer>
  );
}
