import { cp, mkdir, mkdtemp, rm } from "node:fs/promises";
import { spawnSync } from "node:child_process";
import { join } from "node:path";

const root = process.env.MEETUP_WORK;
await mkdir(root, { recursive: true });
const staging = await mkdtemp(join(root, "build-"));
try {
  for (const name of [
    "src",
    "public",
    "astro.config.mjs",
    "package.json",
    "package-lock.json",
  ]) {
    await cp(name, join(staging, name), { recursive: true });
  }
  for (const args of [
    ["ci", "--no-audit", "--no-fund"],
    ["run", "build"],
  ]) {
    const result = spawnSync(
      process.platform === "win32" ? "npm.cmd" : "npm",
      args,
      {
        cwd: staging,
        stdio: "inherit",
        shell: process.platform === "win32",
      },
    );
    if (result.status !== 0) throw new Error("npm " + args[0] + " failed");
  }
} finally {
  await rm(staging, { recursive: true, force: true });
}
