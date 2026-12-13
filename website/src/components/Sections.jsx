import { useReveal, RELEASES_URL } from "../hooks.js";
import { FAQ_GROUPS, STORY, FEATURES, HOW, CTA, FOOT, ISSUES, EMAIL, GH, HERO } from "../content.js";
import * as I from "./Icons.jsx";
import { WinBtn, AndBtn } from "./Dl.jsx";

export function Section({ id, title, lead, className = "", children }) {
  const ref = useReveal();
  return (
    <section id={id} className={className}><div ref={ref} className="wrap rv">
      <h2>{title}</h2>{lead && <p className="lead">{lead}</p>}{children}
    </div></section>
  );
}
export const Story = () => (
  <Section id="story" title={STORY.title} className="split">
    <div>{STORY.p.map((t) => <p key={t}>{t}</p>)}<p className="muted">{STORY.by}</p></div>
  </Section>
);
export const Features = () => (
  <Section id="features" title={FEATURES.title}>
    <div className="grid two">
      {FEATURES.groups.map(([icon, title, text, list]) => { const Ic = I[icon]; return (
        <article className="card" key={title}><Ic className="ico" /><h3>{title}</h3><p>{text}</p><ul>{list.map((x) => <li key={x}>{x}</li>)}</ul></article>
      ); })}
    </div>
  </Section>
);
export const How = () => (
  <Section id="how" title={HOW.title}>
    <ol className="grid three">{HOW.steps.map(([t, p], i) => <li key={t}><span className="num">0{i + 1}</span><h3>{t}</h3><p>{p}</p></li>)}</ol>
  </Section>
);
export function Faq({ apk }) {
  const sha = apk.sha256 || (apk.failed ? "not available yet" : "loading\u2026");
  return (
    <Section id="faq" title="Questions">
      {FAQ_GROUPS.map((g) => (
        <div className="faq" key={g.name}>
          <h3>{g.name}</h3>
          {g.items.map((f) => (
            <details key={f.q}><summary>{f.q}</summary><div className="a" dangerouslySetInnerHTML={{ __html: f.a.replace("{{SHA}}", sha) }} /></details>
          ))}
        </div>
      ))}
    </Section>
  );
}
export const FinalCta = ({ apk }) => (
  <Section id="download" title={CTA.title} lead={CTA.body} className="cta">
    <div className="btns"><WinBtn /><AndBtn apk={apk} cls="outline" /></div>
    <p className="muted">{HERO.req} · <a href={RELEASES_URL}>All releases</a>{apk.version && " · Android " + apk.version}</p>
  </Section>
);
export const Footer = () => (
  <footer><div className="wrap">
    <strong>{FOOT.tag}</strong>
    <nav aria-label="Footer">
      {[["#story", "Story"], ["#features", "Features"], ["#faq", "FAQ"], [ISSUES, "Help & Contact"], ["privacy.html", "Privacy Policy"], ["terms.html", "Terms of Use"], [GH, "GitHub"], ["mailto:" + EMAIL, EMAIL]].map(([h, t]) => <a key={t} href={h}>{t}</a>)}
    </nav>
    <p className="muted">© 2026 Move It. All rights reserved. Claude is a trademark of Anthropic; ChatGPT is a trademark of OpenAI. Move It is an independent project, not affiliated with or endorsed by either company.</p>
  </div></footer>
);
