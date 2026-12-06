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

// 2. THE STORY BEHIND MOVE IT: one section, three stages (The Problem, The Idea, The Journey)
export function Story() {
  const { problem: P, idea: D, journey: J } = STORY;
  return (
    <section id="story" className="alt"><div className="wrap">
      <Head label={STORY.label} title={STORY.title} lead={STORY.lead} />
      <ol className="tl wide-tl">
        {/* stage 1 */}
        <Rv as="li" className="tl-i">
          <span className="tl-n">01</span>
          <div>
            <h3>{P.title}</h3>
            <div className="two">
              <div className="prose">
                <p>{P.intro}</p>
                <ul className="chips" aria-label="What I wanted to move">{P.things.map((t) => <li key={t}>{t}</li>)}</ul>
                <p>{P.think}</p>
                <ol className="plan" aria-label="The plan">{P.plan.map((t) => <li key={t}>{t}</li>)}</ol>
                <p>{P.but}</p>
              </div>
              <div className="prose">
                <ul className="nots">{P.nots.map((t) => <li key={t}><I.Cross className="x" />{t}</li>)}</ul>
                <p>{P.want}</p>
                <div className="quote">{P.quote}</div>
                <p>{P.how}</p>
                <p className="strong">{P.end}</p>
              </div>
            </div>
          </div>
        </Rv>
        {/* stage 2 */}
        <Rv as="li" className="tl-i">
          <span className="tl-n">02</span>
          <div>
            <h3>{D.title}</h3>
            <div className="two">
              <div className="prose">
                <div className="quote">{D.head}</div>
                <p>{D.lead}</p>
                <p>{D.quote[0]}</p>
                <p>{D.quote[1]}</p>
              </div>
              <div className="prose">
                <p>{D.a}</p>
                <p>{D.b}</p>
                <p className="strong">{D.c}</p>
              </div>
            </div>
          </div>
        </Rv>
        {/* stage 3 */}
        <Rv as="li" className="tl-i">
          <span className="tl-n">03</span>
          <div>
            <h3>{J.title}</h3>
            <div className="two">
              <div className="prose">
                <div className="quote">{J.head}</div>
                <p>{J.yes}</p>
                <p>{J.me}</p>
                <ul className="said">{J.said.map((t) => <li key={t}>{t}</li>)}</ul>
                <p>{J.then}</p>
                <p className="strong">{J.flex}</p>
              </div>
              <div className="ba">
                <figure><figcaption>The Before</figcaption><blockquote>{J.before}</blockquote></figure>
                <figure className="after"><figcaption>The After</figcaption><blockquote>{J.after}</blockquote></figure>
                <p className="strong">{J.end}</p>
              </div>
            </div>
            <details className="jmore">
              <summary>{J.moreLabel}</summary>
              <ol className="tl wide-tl">
                {J.steps.map((s, i) => (
                  <li key={s.t} className="tl-i">
                    <span className="tl-n">0{i + 1}</span>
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
                  </li>
                ))}
              </ol>
            </details>
            <div className="prose reality">
              <div className="quote">{J.reality.title}</div>
              <p>{J.reality.body}</p>
              <p>{J.reality.a}</p>
              <p className="strong">{J.reality.b}</p>
            </div>
          </div>
        </Rv>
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
    <section id="how" className="alt"><div className="wrap">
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
