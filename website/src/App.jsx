import { useApk, useOs, useLatestRelease, ReleaseCtx } from "./hooks.js";
import Header from "./components/Header.jsx";
import Hero from "./components/Hero.jsx";
import { Story, Problem, PlanB, Vibe, Journey, Growth, Intro, How, Reality, Faq, FinalCta, Footer } from "./components/Sections.jsx";

// Order: 1 Hero, 2 Story, 3 Problem, 4 Plan B, 5 Vibe, 6 Journey, 6b Growth (software / drivers / folders), 7 Intro + features, 8 How, 9 Reality, (FAQ anchor), 10 Final CTA, 11 Footer
export default function App() {
  const apk = useApk();
  const os = useOs();
  const rel = useLatestRelease();
  return (
    <ReleaseCtx.Provider value={rel}>
      <Header os={os} apk={apk} />
      <main>
        <Hero os={os} apk={apk} />
        <Story />
        <Problem />
        <PlanB />
        <Vibe />
        <Journey />
        <Growth />
        <Intro />
        <How />
        <Reality />
        <Faq apk={apk} />
        <FinalCta apk={apk} />
      </main>
      <Footer />
    </ReleaseCtx.Provider>
  );
}
