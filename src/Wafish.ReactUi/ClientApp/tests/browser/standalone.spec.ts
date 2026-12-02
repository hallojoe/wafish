import { test, expect } from "@playwright/test";

test("the standalone console isolates targets and uses each gateway's sign-in settings", async ({
  page,
  request,
}) => {
  async function verifyGateway() {
    await expect(
      page.getByRole("heading", { name: "Overview", exact: true }),
    ).toBeVisible();
    await expect(page.getByText("Connected", { exact: true })).toBeVisible();
    await page
      .getByRole("link", { name: "Configuration", exact: true })
      .click();
    await page
      .getByRole("link", { name: "Import & export", exact: true })
      .click();
    const downloaded = page.waitForEvent("download");
    await page.getByRole("button", { name: "Export configuration" }).click();
    expect((await downloaded).suggestedFilename()).toBe("gateway-config.json");
  }
  await page.goto("http://127.0.0.1:5235/");
  await page.getByRole("link", { name: "east" }).click();
  await page.getByLabel("Username", { exact: true }).fill("admin");
  await page
    .getByLabel("Password", { exact: true })
    .fill(process.env.UI_TEST_PASSWORD!);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await verifyGateway();
  await page.getByRole("link", { name: "Switch target" }).click();
  await page.getByRole("link", { name: "west" }).click();
  await expect(page.getByLabel("API key")).toBeVisible();
  await page.getByLabel("API key").fill(process.env.UI_TEST_PASSWORD!);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await verifyGateway();
  const denied = await request.get(
    "http://127.0.0.1:5235/wafish/api/console/v1/bootstrap",
    {
      headers: { Origin: "http://localhost:5235" },
    },
  );
  expect(denied.status()).toBe(403);
});
