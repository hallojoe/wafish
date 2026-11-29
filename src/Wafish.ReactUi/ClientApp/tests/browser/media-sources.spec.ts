import { test, expect } from "@playwright/test";

test("operators can save, validate, and activate a named storage source", async ({
  page,
}) => {
  await page.goto(
    "https://127.0.0.1:5229/edge/manage/ui/settings/media-sources",
  );
  await page.getByLabel("Username", { exact: true }).fill("admin");
  await page
    .getByLabel("Password", { exact: true })
    .fill(process.env.UI_TEST_PASSWORD!);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(
    page.getByRole("heading", { name: "Media sources", exact: true }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Add source" }).click();
  await page.getByLabel("Name", { exact: true }).fill("press");
  await page.getByLabel("Object prefix").fill("published");
  await page.getByRole("button", { name: "Validate draft" }).click();
  await expect(page.getByText("Validation passed.")).toBeVisible();
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page.getByText("Draft saved.")).toBeVisible();
  await page.getByRole("button", { name: "Activate saved draft" }).click();
  await expect(page.getByText("press · catalog · published")).toBeVisible();
  await page.reload();
  await expect(page.getByText("press · catalog · published")).toBeVisible();
});
