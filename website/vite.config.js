import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// base "./" so the built site works from https://aryangupta-builds.github.io/Move-it/ (a sub-folder), not only from a domain root.
export default defineConfig({ base: "./", plugins: [react()], build: { outDir: "dist", chunkSizeWarningLimit: 900 } });
