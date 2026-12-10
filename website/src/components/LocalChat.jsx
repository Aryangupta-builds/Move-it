import { useReveal } from "../hooks.js";
import { CHAT } from "../content.js";

export default function LocalChat() {
  const head = useReveal();
  const body = useReveal();
  return (
    <section id="local-chat"><div className="wrap">
      <div ref={head} className="rv head">
        <span className="eyebrow">{CHAT.label}</span>
        <h2>{CHAT.title}</h2>
        <p className="lead2">{CHAT.lead}</p>
        <p className="chat-status">{CHAT.status}</p>
      </div>
      <div ref={body} className="rv chat-cols">
        {CHAT.groups.map((g) => (
          <div key={g.name} className="chat-col">
            <h3>{g.name}</h3>
            {g.items.length ? <ul>{g.items.map((t) => <li key={t}>{t}</li>)}</ul> : <p>{g.empty}</p>}
          </div>
        ))}
      </div>
      <p className="chat-note">{CHAT.note}</p>
    </div></section>
  );
}
