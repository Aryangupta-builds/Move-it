import { useApk, useOs, useLatestRelease, ReleaseCtx } from "./hooks.js";
import Header from "./components/Header.jsx";
import Hero from "./components/Hero.jsx";
import { Story, Features, How, Faq, FinalCta, Footer } from "./components/Sections.jsx";

// Order: 1 Hero, 2 Story (Problem, Idea, Journey), 3 Features (4 groups), 4 How it works, 5 FAQ, 6 Final download, 7 Footer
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
        <Features />
        <How />
        <Faq apk={apk} />
        <FinalCta apk={apk} />
      </main>
      <Footer />
    </ReleaseCtx.Provider>
  );
}
