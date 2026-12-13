import { CHAT } from "../content.js";
import { Section } from "./Sections.jsx";

export default function LocalChat() {
  return (
    <Section id="local-chat" title={CHAT.title} lead={CHAT.lead} className="band">
      <dl className="grid three">{CHAT.points.map(([t, p]) => <div className="card" key={t}><dt>{t}</dt><dd>{p}</dd></div>)}</dl>
      <p className="muted"><strong>{CHAT.status}</strong> {CHAT.note}</p>
    </Section>
  );
}
