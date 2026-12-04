import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// Dev: the API runs on http://localhost:5045 and Vite proxies /api to it.
// Build: the app is written into the API's wwwroot so one server hosts both.
export default defineConfig({
  plugins: [react()],
  server: { proxy: { "/api": "http://localhost:5045" } },
  build: { outDir: "../src/OrderAssistant.Api/wwwroot", emptyOutDir: true },
});
