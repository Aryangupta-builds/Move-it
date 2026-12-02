import { useEffect, useRef, useState } from "react";
import { prefersReducedMotion } from "../hooks.js";

// Opening animation on a black screen: the logo arrives in two halves, they join, the logo zooms, then it flies to the header logo.
// Short (about 3 s), skipped for reduced motion, shown once per browser session, and it never blocks the page if anything fails.
const SIZE = 150;

function shouldPlay() {
  if (typeof window === "undefined" || prefersReducedMotion()) return false;
  try { if (sessionStorage.getItem("moveit-splash")) return false; sessionStorage.setItem("moveit-splash", "1"); } catch { /* storage blocked: just play */ }
  return true;
}

export default function Splash() {
  const [play] = useState(shouldPlay);
  const [done, setDone] = useState(!play);
  const root = useRef(null), mark = useRef(null), left = useRef(null), right = useRef(null);

  useEffect(() => {
    if (!play) return;
    document.documentElement.classList.add("splash-on");
    const finish = () => { document.documentElement.classList.remove("splash-on"); setDone(true); };
    const safety = setTimeout(finish, 5000);
    let anims = [];
    try {
      const E = "cubic-bezier(.2,.8,.2,1)", E2 = "cubic-bezier(.65,0,.35,1)";
      const L = left.current, R = right.current, M = mark.current, O = root.current;
      // 1. the halves slide in from both sides and fade in
      const a1 = L.animate([{ transform: "translateX(-90px)", opacity: 0 }, { transform: "translateX(0)", opacity: 1 }], { duration: 750, easing: E, fill: "both" });
      const a2 = R.animate([{ transform: "translateX(90px)", opacity: 0 }, { transform: "translateX(0)", opacity: 1 }], { duration: 750, easing: E, fill: "both" });
      // 2. once joined, the whole logo zooms in a little
      const a3 = M.animate([{ transform: "scale(1)" }, { transform: "scale(1.35)" }], { duration: 650, delay: 800, easing: E, fill: "both" });
      // 3. then it flies to the header logo while the black screen fades away
      const target = document.querySelector(".topbar .brand img");
      const t = target ? target.getBoundingClientRect() : null;
      const fly = () => {
        let kf;
        if (t && t.width > 0) {
          const dx = t.left + t.width / 2 - window.innerWidth / 2, dy = t.top + t.height / 2 - window.innerHeight / 2, s = t.width / SIZE;
          kf = [{ transform: "translate(0,0) scale(1.35)" }, { transform: `translate(${dx}px,${dy}px) scale(${s})` }];
        } else kf = [{ transform: "scale(1.35)", opacity: 1 }, { transform: "scale(1.9)", opacity: 0 }];
        const a4 = M.animate(kf, { duration: 900, easing: E2, fill: "both" });
        const a5 = O.animate([{ backgroundColor: "rgba(0,0,0,1)" }, { backgroundColor: "rgba(0,0,0,0)" }], { duration: 800, delay: 120, easing: "ease-in", fill: "both" });
        anims.push(a4, a5);
        a4.onfinish = () => { clearTimeout(safety); finish(); };
      };
      const timer = setTimeout(fly, 1550);
      anims = [a1, a2, a3];
      return () => { clearTimeout(timer); clearTimeout(safety); anims.forEach((a) => { try { a.cancel(); } catch { /* ignore */ } }); document.documentElement.classList.remove("splash-on"); };
    } catch {
      finish();
    }
    return () => { clearTimeout(safety); document.documentElement.classList.remove("splash-on"); };
  }, [play]);

  if (done) return null;
  return (
    <div className="splash" ref={root} aria-hidden="true">
      <div className="splash-mark" ref={mark} style={{ width: SIZE, height: SIZE }}>
        <img ref={left} src="logo.png" alt="" width={SIZE} height={SIZE} style={{ clipPath: "inset(0 50% 0 0)" }} />
        <img ref={right} src="logo.png" alt="" width={SIZE} height={SIZE} style={{ clipPath: "inset(0 0 0 50%)" }} />
      </div>
    </div>
  );
}
