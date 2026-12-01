import { useEffect, useRef, useState } from "react";

export const RELEASES_URL = "https://github.com/Aryangupta-builds/Move-it/releases/latest";
export const APK_FALLBACK = "https://github.com/Aryangupta-builds/Move-it/raw/main/Companion/MoveIt-Companion.apk";

// apk.json is written by the android-companion workflow next to the site: version, size, build date, SHA-256 and the download url.
export function useApk() {
  const [apk, setApk] = useState({ url: APK_FALLBACK, version: null, size: null, built: null, sha256: null, failed: false });
  useEffect(() => {
    let live = true;
    fetch("apk.json", { cache: "no-store" })
      .then((r) => (r.ok ? r.json() : null))
      .then((j) => { if (live && j) setApk({ url: j.url || APK_FALLBACK, version: j.version || null, size: j.size || null, built: j.built || null, sha256: j.sha256 || null, failed: false }); })
      .catch(() => { if (live) setApk((a) => ({ ...a, failed: true })); });
    return () => { live = false; };
  }, []);
  return apk;
}

export const prefersReducedMotion = () => typeof window !== "undefined" && window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

export function webglOk() {
  try { const c = document.createElement("canvas"); return !!(c.getContext("webgl2") || c.getContext("webgl")); } catch { return false; }
}

// adds the class "in" once the element scrolls into view (scroll animation); plain visible when motion is reduced
export function useReveal() {
  const ref = useRef(null);
  useEffect(() => {
    const el = ref.current; if (!el) return;
    if (prefersReducedMotion() || !("IntersectionObserver" in window)) { el.classList.add("in"); return; }
    const io = new IntersectionObserver((en) => en.forEach((x) => { if (x.isIntersecting) { x.target.classList.add("in"); io.unobserve(x.target); } }), { threshold: 0.12 });
    io.observe(el);
    return () => io.disconnect();
  }, []);
  return ref;
}

export function useScrolled(px = 24) {
  const [s, setS] = useState(false);
  useEffect(() => {
    const f = () => setS(window.scrollY > px);
    f(); window.addEventListener("scroll", f, { passive: true });
    return () => window.removeEventListener("scroll", f);
  }, [px]);
  return s;
}

// true while the element is on screen (the 3D scene stops drawing when nobody can see it)
export function useVisible() {
  const ref = useRef(null); const [v, setV] = useState(true);
  useEffect(() => {
    const el = ref.current; if (!el || !("IntersectionObserver" in window)) return;
    const io = new IntersectionObserver(([e]) => setV(e.isIntersecting), { threshold: 0.01 });
    io.observe(el); return () => io.disconnect();
  }, []);
  return [ref, v];
}

export const fmtMB = (b) => (b ? (b / 1048576).toFixed(1) + " MB" : null);
