import React from "react";
import { createRoot } from "react-dom/client";
import App from "./App.jsx";
import "@fontsource-variable/inter";
import "./styles.css";

// If anything in the page crashes, show the error on screen instead of a blank black page.
class Guard extends React.Component {
  constructor(p) { super(p); this.state = { err: null }; }
  static getDerivedStateFromError(err) { return { err }; }
  render() {
    if (!this.state.err) return this.props.children;
    return (
      <div style={{ padding: 18, color: "var(--strong)", background: "var(--bg)", minHeight: "100vh" }}>
        <h2>Move It: page error</h2>
        <pre style={{ whiteSpace: "pre-wrap" }}>{String(this.state.err && (this.state.err.stack || this.state.err))}</pre>
      </div>
    );
  }
}

createRoot(document.getElementById("root")).render(<Guard><App /></Guard>);
