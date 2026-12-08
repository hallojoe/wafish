// Run only against the isolated Meetup topology named in WAFISH_TOPOLOGY_ID.
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { homedir } from "node:os";
import { join } from "node:path";
import { randomUUID } from "node:crypto";
import {
  chromium,
  expect,
} from "../src/Wafish.ReactUi/ClientApp/node_modules/@playwright/test/index.mjs";

const topology = process.env.WAFISH_TOPOLOGY_ID;
const edition = (process.env.Community ?? "FoodClub").toLowerCase();
const origin = new URL(
  process.env.WAFISH_VISITOR_ORIGIN ??
    "https://" + edition + ".dev.localhost:7443",
);
const inbox = new URL(process.env.MEETUP_INBOX);
assert(topology?.startsWith("meetup-verification-"));
assert(
  origin.protocol === "https:" &&
    [edition + ".dev.localhost", "localhost"].includes(origin.hostname),
);
assert(["localhost", "127.0.0.1", "[::1]"].includes(inbox.hostname));
const secrets = JSON.parse(
  (
    await readFile(
      process.env.WAFISH_APPHOST_SECRETS_FILE ??
        join(
          homedir(),
          ".microsoft/usersecrets/cb3f795d-3f7b-45b3-ad5b-f4cba4413556/secrets.json",
        ),
      "utf8",
    )
  ).replace(/^\uFEFF/, ""),
);
const credential =
  secrets["Parameters:" + topology + "-meetup-" + edition + "-console-key"];
assert(credential, "Missing topology console credential");
const key = randomUUID();
const browser = await chromium.launch();
try {
  const page = await browser.newPage();
  const url = (path) => new URL(path, origin).href;
  const admin = url("/apigateway/api/messaging/meetup/");
  const headers = { "X-Api-Key": credential };
  assert.equal(
    (await page.request.get(admin + "records/contacts")).status(),
    401,
  );
  assert.equal(
    (
      await page.request.get(
        admin.replace("/meetup/", "/other/") + "records/contacts",
        { headers },
      )
    ).status(),
    404,
  );
  await page.goto(url("/console/settings/messaging"));
  await page.getByLabel("API key").fill(credential);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(
    page.getByRole("heading", { name: "Messaging", exact: true }),
  ).toBeVisible();

  await page.getByRole("button", { name: "Lists", exact: true }).click();
  await page.getByLabel("List name", { exact: true }).fill(key);
  await page.getByLabel("Display title").fill("Newsletter " + key);
  await page.getByRole("button", { name: "Save list" }).click();
  await expect(
    page.getByRole("cell", { name: "Newsletter " + key }),
  ).toBeVisible();
  const email = key + "@example.test";
  const signup = await page.request.post(url("/_wafish/messaging/subscribe"), {
    data: { email, lists: [key], locale: "en" },
  });
  assert.equal(signup.status(), 202);
  const search = new URL("api/v1/search", inbox);
  search.searchParams.set("query", "to:" + email);
  async function captured(subject) {
    let summary;
    await expect
      .poll(
        async () => {
          const results = await (await page.request.get(search.href)).json();
          summary = results.messages.find(
            (message) => message.Subject === subject,
          );
          return Boolean(summary);
        },
        { timeout: 30000 },
      )
      .toBe(true);
    return (
      await page.request.get(
        new URL("api/v1/message/" + summary.ID, inbox).href,
      )
    ).json();
  }
  await page.getByRole("button", { name: "Overview", exact: true }).click();
  await page.getByRole("button", { name: "Send test email" }).click();
  await expect(page.getByLabel("Published template")).toContainText(
    "booking.notification",
  );
  await page.getByLabel("Subject", { exact: true }).fill(key);
  await page.getByLabel("Details", { exact: true }).fill("Test details");
  await page.getByLabel("Test recipient").fill(email);
  await expect(
    page.getByRole("region", { name: "Email preview" }),
  ).toContainText("Test details");
  await page.getByRole("button", { name: "Send test", exact: true }).click();
  await expect(
    page.getByText("Test queued for " + email + ".", { exact: true }),
  ).toBeVisible();
  assert.equal(
    new URL(
      await page
        .getByRole("link", { name: "Open Mailpit" })
        .getAttribute("href"),
    ).origin,
    inbox.origin,
  );
  const popup = page.waitForEvent("popup");
  await page.getByRole("link", { name: "Open Mailpit" }).click();
  const mailpit = await popup;
  await expect(mailpit.getByText(key, { exact: true }).first()).toBeVisible({
    timeout: 30000,
  });
  await mailpit.close();
  await page.getByRole("link", { name: "View delivery" }).click();
  await expect(
    page.getByRole("heading", { name: "Delivery status" }),
  ).toBeVisible();
  assert.equal((await captured(key)).Text.trim(), "Test details");
  const confirmation = await captured("Confirm your subscription");
  const target = new URL(confirmation.Text.match(/https:\/\/\S+/)[0]);
  assert.equal(target.origin, origin.origin);
  await page.goto(target.href);
  await expect(
    page.getByRole("button", { name: "Confirm subscription" }),
  ).toBeVisible();
  const confirmationResult = page.waitForResponse(
    (response) =>
      response.request().method() === "POST" && response.url() === target.href,
  );
  await page.getByRole("button", { name: "Confirm subscription" }).click();
  assert.equal((await confirmationResult).status(), 200);
  const preferenceLink = await page
    .getByRole("link", { name: "Manage preferences" })
    .getAttribute("href");
  const proof = {
    preferenceToken: new URL(preferenceLink, target).searchParams.get("token"),
  };
  assert(proof.preferenceToken);
  const preferences = url("/_wafish/messaging/preferences");
  assert.deepEqual(
    (
      await (
        await page.request.get(preferences, {
          params: { token: proof.preferenceToken },
        })
      ).json()
    ).lists,
    [key],
  );
  assert.equal(
    (
      await page.request.post(preferences + "/link", {
        data: { token: proof.preferenceToken },
      })
    ).status(),
    403,
  );
  const smtp = new URL(process.env.MEETUP_SMTP);
  assert(["localhost", "127.0.0.1", "[::1]"].includes(smtp.hostname));
  assert.equal(
    (
      await page.request.put(admin + "providers/Subscription", {
        headers,
        data: {
          host: smtp.hostname,
          port: Number(smtp.port),
          security: "Loopback",
          fromAddress: "newsletter@example.test",
          fromName: "Local newsletter",
          dkimSelector: "meetup",
          dkimCredential: "mail-signing",
        },
      })
    ).status(),
    204,
  );
  const campaignSubject = "Newsletter " + key;
  assert(
    (
      await page.request.post(admin + "campaigns", {
        headers,
        data: {
          title: campaignSubject,
          lists: [key],
          template: "booking.notification",
          locale: "en",
          variables: { subject: campaignSubject, details: "Local campaign" },
          due: new Date().toISOString(),
        },
      })
    ).ok(),
  );
  const newsletter = await captured(campaignSubject);
  const raw = await (
    await page.request.get(
      new URL("api/v1/message/" + newsletter.ID + "/raw", inbox).href,
    )
  ).text();
  const unsubscribe = new URL(
    raw
      .replace(/\r?\n[ \t]+/g, " ")
      .match(/^List-Unsubscribe:\s*<([^>]+)>/im)[1],
  );
  assert.equal(unsubscribe.origin, origin.origin);
  assert.equal((await page.request.get(unsubscribe.href)).status(), 200);
  const currentLists = async () =>
    (
      await (
        await page.request.get(preferences, {
          params: { token: proof.preferenceToken },
        })
      ).json()
    ).lists;
  assert.deepEqual(await currentLists(), [key]);
  for (let attempt = 0; attempt < 2; attempt++) {
    assert.equal(
      (
        await page.request.post(unsubscribe.href, {
          form: { "List-Unsubscribe": "One-Click" },
        })
      ).status(),
      204,
    );
  }
  assert.deepEqual(await currentLists(), []);
  assert.equal(
    (
      await page.request.post(preferences, {
        data: {
          token: proof.preferenceToken,
          lists: [],
          marketingOptOut: true,
        },
      })
    ).status(),
    204,
  );

  const scheduled = await page.request.post(admin + "campaigns", {
    headers,
    data: {
      title: key,
      lists: [key],
      template: "booking.notification",
      locale: "en",
      variables: { subject: key, details: "Scheduled" },
      due: new Date(Date.now() + 3600000).toISOString(),
    },
  });
  assert(scheduled.ok());
  const id = await scheduled.json();
  assert.equal(
    (
      await page.request.post(admin + "campaigns/" + id + "/cancel", {
        headers,
      })
    ).status(),
    204,
  );
  const progress = await (
    await page.request.get(admin + "campaigns/" + id, { headers })
  ).json();
  assert.equal(progress.cancelled, true);
  console.log(
    "PASS console login, denied access, site isolation, list setup, visitor confirmation, opt-out, test email, cancellation.",
  );
} finally {
  await browser.close();
}
