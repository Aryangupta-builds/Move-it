import { useApk } from "./hooks.js";
import Header from "./components/Header.jsx";
import Hero from "./components/Hero.jsx";
import { Story, Transfer, How, Features, Showcase, DownloadSection, Privacy, Faq, Footer } from "./components/Sections.jsx";

export default function App() {
  const apk = useApk();
  return (
    <>
      <Header apk={apk} />
      <main>
        <Hero apk={apk} />
        <Story />
        <Transfer />
        <How />
        <Features />
        <Showcase />
        <DownloadSection apk={apk} />
        <Privacy />
        <Faq apk={apk} />
      </main>
      <Footer />
    </>
  );
}
