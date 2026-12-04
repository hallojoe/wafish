// Run against a fresh verification topology. This check books and cancels demo events.
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { homedir } from "node:os";
import { join } from "node:path";
import {
  chromium,
  expect,
} from "../src/Wafish.ReactUi/ClientApp/node_modules/@playwright/test/index.mjs";

const topology = process.env.WAFISH_TOPOLOGY_ID;
const edition = process.env.Community ?? "FoodClub";
const hostname = edition.toLowerCase() + ".dev.localhost";
const origin = process.env.WAFISH_VISITOR_ORIGIN ?? "https://" + hostname + ":7443";
assert(
  ["FoodClub", "DeveloperGroup"].includes(edition) &&
    topology?.startsWith("meetup-verification-") &&
    new URL(origin).protocol === "https:" &&
    [hostname, "localhost"].includes(new URL(origin).hostname),
  "Select an isolated meetup-verification-* topology and its localhost origin.",
);
const secretsFile =
  process.env.WAFISH_APPHOST_SECRETS_FILE ??
  join(
    homedir(),
    ".microsoft/usersecrets/cb3f795d-3f7b-45b3-ad5b-f4cba4413556/secrets.json",
  );
const secrets = JSON.parse(
  (await readFile(secretsFile, "utf8")).replace(/^\uFEFF/, ""),
);
const browser = await chromium.launch();
const mail = process.env.MEETUP_INBOX;
const email = (user) => user + "@example.test";
const sessions = new WeakMap();
async function login(username) {
  const page = await browser.newPage();
  const password =
    secrets[
      "Parameters:" +
        topology +
        "-meetup-" +
        edition.toLowerCase() +
        "-" +
        username +
        "-password"
    ];
  assert(password, "Missing local development password for " + username);
  await page.goto(origin + "/logged-in/account/");
  await page.locator("#username").fill(username);
  await page.locator("#password").fill(password);
  const sessionResponse = page.waitForResponse(
    (r) => r.url() === origin + "/_wafish/auth/session" && r.ok(),
  );
  await page.locator("#kc-login").click();
  await page.waitForURL(origin + "/logged-in/account/");
  await expect(
    page.getByText("Signed in with community demo", { exact: false }),
  ).toBeVisible();
  sessions.set(page, await (await sessionResponse).json());
  return page;
}
async function mutate(page, path, method, data) {
  const session = sessions.get(page);
  return page.request.fetch(origin + path, {
    method,
    data,
    headers: { Origin: origin, "X-Wafish-CSRF": session.csrfToken },
  });
}
async function verifyRestart() {
  const page = await login("host");
  const events = await (await page.request.get(origin + "/api/events")).json();
  assert.equal(events.find((e) => e.id === "workshop").venue, "Community hall");
  assert.equal(events.find((e) => e.id === "club-night").cancelled, true);
  const roster = await (
    await page.request.get(origin + "/api/host/workshop")
  ).json();
  assert.deepEqual(
    roster.filter((row) => row.status === "confirmed").map((row) => row.email),
    [email("waiting")],
  );
  console.log(
    "PASS: host overrides, cancelled event and promoted booking persisted",
  );
}
async function outageBooking() {
  const page = await login("host");
  const result = await mutate(page, "/api/me/workshop", "POST", {
    email: email("mail-offline"),
    joinWaitlist: true,
  });
  assert.equal(result.status(), 200);
  assert.equal((await result.json()).status, "waiting");
  console.log("PASS: booking committed during mail outage");
}
try {
  if (process.argv.includes("--restart")) await verifyRestart();
  else if (process.argv.includes("--mail-offline")) await outageBooking();
  else await walkthrough();
} catch (error) {
  // Playwright diagnostics can include session cookies. Report only the error summary.
  console.error(
    String(error.message).split("Call log:")[0].split("Cookie:")[0],
  );
  process.exitCode = 1;
} finally {
  await browser.close();
}

async function walkthrough() {
  const [sam, alex, host] = await Promise.all(
    ["sam", "alex", "host"].map(login),
  );
  assert.equal((await sam.request.get(origin + "/api/host/")).status(), 403);
  await sam.goto(origin + "/events/");
  await expect(sam.getByLabel("Month", { exact: true })).toBeVisible();
  assert.equal(
    (await sam.request.get(origin + "/logged-in/host/")).status(),
    403,
  );
  assert.equal(
    (
      await mutate(sam, "/api/me/absent", "POST", { email: email("nobody") })
    ).status(),
    404,
  );
  assert.equal(
    (
      await mutate(sam, "/api/me/workshop", "POST", { email: "invalid" })
    ).status(),
    400,
  );
  assert.equal(
    (
      await mutate(sam, "/api/me/drop-in", "POST", { email: email("sam") })
    ).status(),
    409,
  );
  assert.equal(
    (await mutate(host, "/api/host/workshop", "PUT", {})).status(),
    400,
  );
  const event = "/api/me/workshop";
  const [a, b] = await Promise.all(
    [sam, alex].map((p, i) =>
      mutate(p, event, "POST", { email: email(i ? "alex" : "sam") }),
    ),
  );
  assert.deepEqual([a.status(), b.status()].sort(), [200, 409]);
  const [winner, other] = a.ok() ? [sam, alex] : [alex, sam];
  assert.equal(
    (await mutate(winner, event, "POST", { email: email("repeat") })).status(),
    200,
  );
  await other.goto(origin + "/events/workshop/");
  await other.getByLabel("Confirmation email").fill(email("waiting"));
  await other.getByRole("button", { name: "Join the waitlist" }).click();
  await expect(other.getByText("Waitlist position 1")).toBeVisible();
  await winner.goto(origin + "/logged-in/events/");
  await winner.getByRole("button", { name: "Cancel booking" }).click();
  await expect(winner.getByText("You have no reservations.")).toBeVisible();
  await other.reload();
  await expect(other.getByText("Confirmed", { exact: true })).toBeVisible();
  const download = other.waitForEvent("download");
  await other
    .getByRole("button", { name: "Download calendar invitation" })
    .click();
  assert.equal((await download).suggestedFilename(), "workshop.ics");
  await host.goto(origin + "/logged-in/host/");
  const workshop = host.locator("article").filter({
    has: host.getByRole("heading", { name: /workshop|small web service/i }),
  });
  await expect(
    workshop.getByText("waiting@example.test", { exact: false }),
  ).toBeVisible();
  await workshop.getByLabel("Venue").fill("Community hall");
  await workshop.getByRole("button", { name: "Save changes" }).click();
  await expect(workshop.getByLabel("Venue")).toHaveValue("Community hall");
  await expect
    .poll(
      async () =>
        (await (await host.request.get(origin + "/api/events")).json()).find(
          (e) => e.id === "workshop",
        ).venue,
    )
    .toBe("Community hall");
  if (mail) {
    await expect
      .poll(
        async () =>
          JSON.stringify(
            await (await host.request.get(mail + "/api/v1/messages")).json(),
          ),
        { timeout: 30000 },
      )
      .toContain("A seat opened");
  }

  const schedule = await (
    await host.request.get(origin + "/api/events")
  ).json();
  const current = schedule.find((e) => e.id === "workshop");
  const closed = {
    venue: current.venue,
    starts: current.starts,
    deadline: new Date(Date.now() - 60000).toISOString(),
  };
  assert.equal(
    (await mutate(host, "/api/host/workshop", "PUT", closed)).status(),
    204,
  );
  assert.equal(
    (
      await mutate(winner, event, "POST", {
        email: email("late"),
        joinWaitlist: true,
      })
    ).status(),
    409,
  );
  assert.equal(
    (
      await mutate(host, "/api/host/workshop", "PUT", {
        ...closed,
        deadline: current.deadline,
      })
    ).status(),
    204,
  );

  if (edition === "DeveloperGroup") {
    const session = sessions.get(sam);
    await sam.route("**/_wafish/auth/session", (route) =>
      route.fulfill({
        json: { ...session, provider: "github", githubLogin: "fixture" },
      }),
    );
    await sam.route("https://api.github.com/users/fixture/repos?*", (route) =>
      route.fulfill({ json: [{ name: "public-example" }] }),
    );
    await sam.goto(origin + "/logged-in/account/");
    await expect(
      sam.getByRole("link", { name: "public-example" }),
    ).toHaveAttribute("href", "https://github.com/fixture/public-example");
    await sam.route("https://api.github.com/users/fixture/repos?*", (route) =>
      route.fulfill({ status: 503 }),
    );
    await sam.reload();
    await expect(
      sam.getByText("GitHub repositories are temporarily unavailable."),
    ).toBeVisible();
    await sam.unroute("**/_wafish/auth/session");
  }

  // The workshop stays available for restart verification. Cancel the seeded full event.
  for (const p of [sam, alex]) {
    assert.equal(
      (
        await mutate(p, "/api/me/club-night", "POST", {
          email: email("queued"),
          joinWaitlist: true,
        })
      ).status(),
      200,
    );
  }
  const queue = await (
    await host.request.get(origin + "/api/host/club-night")
  ).json();
  assert.equal(queue.filter((row) => row.status === "waiting").length, 2);
  assert.equal(
    (await (await alex.request.get(origin + "/api/me/")).json()).find(
      (e) => e.event === "club-night",
    ).position,
    2,
  );
  assert.equal(
    (await mutate(sam, "/api/me/club-night", "DELETE")).status(),
    204,
  );
  assert.equal(
    (await (await alex.request.get(origin + "/api/me/")).json()).find(
      (e) => e.event === "club-night",
    ).position,
    1,
  );
  assert.equal(
    (
      await mutate(host, "/api/host/club-night", "PUT", { cancel: true })
    ).status(),
    204,
  );
  assert.equal(
    (
      await mutate(host, "/api/me/club-night", "POST", {
        email: email("late"),
        joinWaitlist: true,
      })
    ).status(),
    409,
  );
  console.log(
    "PASS: local identities, seat race, duplicate booking, waitlist, promotion, calendar, host authorization, schedule and cancellation",
  );
}
