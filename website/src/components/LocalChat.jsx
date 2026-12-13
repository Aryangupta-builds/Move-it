import { useReveal } from "../hooks.js";
import { CHAT } from "../content.js";
import * as I from "./Icons.jsx";

const ACC = ["blue", "violet", "green", "amber", "rose", "blue"];

export default function LocalChat() {
  const head = useReveal();
  const body = useReveal();
  return (
    <section id="local-chat" className="alt"><div className="wrap">
      <div ref={head} className="rv head">
        <span className="eyebrow">{CHAT.label}</span>
        <h2>{CHAT.title}</h2>
        <p className="lead2">{CHAT.lead}</p>
      </div>
      <ul ref={body} className="rv lc-grid">
        {CHAT.cards.map(([icon, title, text], i) => {
          const Ic = I[icon];
          return <li key={title} className={"a-" + ACC[i]}><Ic className="ico" /><h3>{title}</h3><p>{text}</p></li>;
        })}
      </ul>
      <p className="chat-note">{CHAT.note}</p>
    </div></section>
  );
}
