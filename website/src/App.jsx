import { useApk, useOs } from "./hooks.js";
import Splash from "./components/Splash.jsx";
import Header from "./components/Header.jsx";
import Hero from "./components/Hero.jsx";
import { Story, Problem, PlanB, Vibe, Journey, Intro, How, Reality, Faq, FinalCta, Footer } from "./components/Sections.jsx";

// Order: opening animation, 1 Hero, 2 Story, 3 Problem, 4 Plan B, 5 Vibe, 6 Journey, 7 Intro + all features, 8 How, 9 Reality, 10 Download, FAQ, Footer
export default function App() {
  const apk = useApk();
  const os = useOs();
  return (
    <>
      <Splash />
      <Header os={os} apk={apk} />
      <main>
        <Hero os={os} apk={apk} />
        <Story />
        <Problem />
        <PlanB />
        <Vibe />
        <Journey />
        <Intro />
        <How />
        <Reality />
        <FinalCta os={os} apk={apk} />
        <Faq apk={apk} />
      </main>
      <Footer />
    </>
  );
}
