import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import App from "@/App";
import { config } from "@/api/client";

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

it("opens the discovered controller fleet and shows only installed workspaces", async () => {
  config.protocol = 1;
  config.standalone = true;
  vi.stubGlobal("matchMedia", () => ({
    matches: false,
    addListener() {},
    removeListener() {},
    addEventListener() {},
    removeEventListener() {},
  }));
  vi.stubGlobal("fetch", async (url: string) => {
    if (url.endsWith("/capabilities")) {
      return Response.json({ protocol: 1, identity: "Manager", role: "controller", controller: true });
    }
    return Response.json({ gateways: [], groups: [], revision: 0 });
  });
  render(<App />);
  await screen.findByRole("heading", { name: "Gateway fleet" });
  expect(screen.getByRole("link", { name: "Switch target" })).toHaveAttribute("href", "/");
  expect(screen.queryByRole("link", { name: "Settings" })).toBeNull();
  expect(screen.queryByRole("link", { name: "Configuration" })).toBeNull();
  fireEvent.click(screen.getByRole("link", { name: "Deployments" }));
  await screen.findByRole("heading", { name: "Fleet deployments" });
});
