import { test, expect } from "@playwright/test";
import AxeBuilder from "@axe-core/playwright";

test("provider workspace retains rejected drafts and requires explicit activation", async ({ page }) => {
  await page.route("**/api/console/v1/capabilities", async route => {
    const response = await route.fetch();
    await route.fulfill({ response, body: (await response.text()).replace('"visitorProviders":false', '"visitorProviders":true') });
  });
  let revision = 0;
  let fail = false;
  let active = "startup";
  let sites: unknown[] = [];
  await page.route("**/api/visitor-providers/local**", async route => {
    const request = route.request();
    if (request.method() === "GET") {
      await route.fulfill({ json: { profiles: { revision, draft: sites }, activeRevision: active === "startup" ? 0 : revision, activeGeneration: active } });
      return;
    }
    if (fail) { await route.fulfill({ status: 409, json: { message: "Revision conflict" } }); return; }
    if (request.url().endsWith("/import")) { revision++; sites = [{ id: "website", origin: "https://site.test", providers: [] }]; }
    if (request.method() === "PUT") { revision++; sites = request.postDataJSON().sites; }
    if (request.url().endsWith("/activate")) { revision++; active = "generation-two"; }
    await route.fulfill({ json: {} });
  });
  await page.goto("/console");
  await page.getByLabel("Username", { exact: true }).fill("admin");
  await page.getByLabel("Password", { exact: true }).fill(process.env.UI_TEST_PASSWORD!);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Overview", exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Settings", exact: true }).click();
  await page.getByRole("link", { name: "Visitor providers", exact: true }).click();
  await page.getByRole("button", { name: "Import startup profiles" }).click();
  await expect(page.getByText(/Persisted revision: 1/)).toBeVisible();
  await page.getByRole("button", { name: "Add provider to website" }).click();
  await expect(page.getByRole("button", { name: "Activate saved draft" })).toBeDisabled();
  const editor = page.getByLabel("Provider profiles");
  await expect(editor).toHaveValue(/github-1/);
  fail = true;
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page.getByRole("alert")).toContainText("Revision conflict");
  await expect(editor).toHaveValue(/github-1/);
  fail = false;
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page.getByText(/Persisted revision: 2/)).toBeVisible();
  await page.getByRole("button", { name: "Validate draft" }).click();
  await expect(page.getByRole("status").filter({ hasText: "Validation passed." })).toBeVisible();
  await page.getByRole("button", { name: "Activate saved draft" }).click();
  await expect(page.getByText("Active generation: generation-two.")).toBeVisible();
  expect((await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21aa"]).analyze()).violations).toEqual([]);
});
