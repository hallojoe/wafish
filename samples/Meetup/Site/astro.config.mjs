import { defineConfig } from "astro/config";
import { resolve } from "node:path";

export default defineConfig({
  output: "static",
  outDir: resolve(process.env.MEETUP_OUTPUT || "dist"),
  trailingSlash: "always",
});
