import { useApk, useOs, useLatestRelease, useSystemTheme, ReleaseCtx } from "./hooks.js";
import Header from "./components/Header.jsx";
import Hero from "./components/Hero.jsx";
import LocalChat from "./components/LocalChat.jsx";
import Compare from "./components/Compare.jsx";
import { Story, Features, How, Faq, FinalCta, Footer } from "./components/Sections.jsx";

// Order: 1 Hero, 2 Story (Problem, Idea, Journey), 3 Features (4 groups) + Local Chat, 4 How it works, 5 FAQ, 6 Final download, 7 Footer
export default function App() {
  useSystemTheme();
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
        <LocalChat />
        <How />
        <Compare />
        <Faq apk={apk} />
        <FinalCta os={os} apk={apk} />
      </main>
      <Footer />
    </ReleaseCtx.Provider>
  );
}
