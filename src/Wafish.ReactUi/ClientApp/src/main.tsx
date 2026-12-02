import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { loadConsoleBootstrap } from "./api/client";
import "./index.css";

const root = createRoot(document.getElementById("root")!);
async function start() {
  try {
    await loadConsoleBootstrap();
    const { default: App } = await import("./App");
    root.render(
      <StrictMode>
        <App />
      </StrictMode>,
    );
  } catch (error) {
    root.render(
      <main role="alert">
        <h1>Console connection failed</h1>
        <p>
          {error instanceof Error ? error.message : "Check the target address."}
        </p>
      </main>,
    );
  }
}
void start();
