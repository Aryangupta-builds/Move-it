import React from "react";
import { createRoot } from "react-dom/client";
import App from "./App.jsx";
import "@fontsource-variable/geist";
import "@fontsource-variable/geist-mono";
import "./styles.css";

// If anything in the page crashes, show the error on screen instead of a blank black page.
class Guard extends React.Component {
  constructor(p) { super(p); this.state = { err: null }; }
  static getDerivedStateFromError(err) { return { err }; }
  render() {
    if (!this.state.err) return this.props.children;
    return (
      <div style={{ padding: 24, fontFamily: "monospace", color: "#EDEDED", background: "#0A0A0A", minHeight: "100vh" }}>
        <h2>MOVE IT: page error</h2>
        <pre style={{ whiteSpace: "pre-wrap" }}>{String(this.state.err && (this.state.err.stack || this.state.err))}</pre>
      </div>
    );
  }
}

createRoot(document.getElementById("root")).render(<Guard><App /></Guard>);
