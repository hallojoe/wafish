const status = document.querySelector("#status");
const privatePage = document.querySelector("[data-private]");
const eventPage = document.querySelector("[data-event]");
const agenda = document.querySelector("[data-agenda]");
const sessionPath = "/_wafish/auth/session";

function element(tag, text) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  return node;
}
function link(text, href) {
  const a = element("a", text);
  a.href = href;
  return a;
}
function button(text, action) {
  const b = element("button", text);
  b.type = "button";
  b.onclick = async () => {
    b.disabled = true;
    try {
      await action();
    } catch (error) {
      status.textContent = error.message;
    } finally {
      b.disabled = false;
    }
  };
  return b;
}
let sessionPromise;
function currentSession() {
  return (sessionPromise ??= request(sessionPath));
}
async function request(path, method = "GET", body) {
  const headers = {};
  if (method !== "GET") {
    headers["X-Wafish-CSRF"] = (await currentSession()).csrfToken;
    if (body) headers["Content-Type"] = "application/json";
  }
  const response = await fetch(path, {
    method,
    headers,
    body: body && JSON.stringify(body),
    cache: "no-store",
  });
  if (!response.ok)
    throw new Error(
      response.status === 409
        ? "Availability changed. Refresh this page for the current options."
        : "Request declined (" + response.status + ").",
    );
  return response.status === 204 ||
    !response.headers.get("content-type")?.includes("json")
    ? null
    : response.json();
}
function when(event) {
  return (
    new Intl.DateTimeFormat(undefined, {
      dateStyle: "full",
      timeStyle: "short",
      timeZone: event.zone,
    }).format(new Date(event.starts)) +
    " (" +
    event.zone +
    ") · " +
    event.venue
  );
}
function availability(e) {
  if (e.cancelled) return "Cancelled";
  if (e.capacity === null) return "Drop in";
  if (new Date(e.deadline) <= new Date()) return "Registration closed";
  if (e.seats === 0) return e.waitlist ? "Full · waitlist available" : "Full";
  return e.seats + (e.seats === 1 ? " seat left" : " seats left");
}
function field(form, label, name, type, value = "", required = true) {
  const wrapper = element("label", label);
  const input = element("input");
  Object.assign(input, { name, type, value, required });
  wrapper.append(input);
  form.append(wrapper);
  return input;
}
function submitForm(form, label, action) {
  const submit = element("button", label);
  form.append(submit);
  form.onsubmit = async (ev) => {
    ev.preventDefault();
    submit.disabled = true;
    try {
      await action(new FormData(form));
    } catch (error) {
      status.textContent = error.message;
    } finally {
      submit.disabled = false;
    }
  };
}
async function showEvent(e) {
  eventPage.append(element("p", when(e)), element("p", availability(e)));
  if (e.capacity !== null && !e.cancelled) {
    const deadline = new Intl.DateTimeFormat(undefined, {
      dateStyle: "medium",
      timeStyle: "short",
      timeZone: e.zone,
    }).format(new Date(e.deadline));
    eventPage.append(
      element("p", "Registration closes " + deadline + " (" + e.zone + ")."),
    );
  }
  if (e.cancelled || e.capacity === null || new Date(e.deadline) <= new Date())
    return;
  const session = await currentSession();
  if (!session.authenticated) {
    eventPage.append(
      link(
        "Sign in to register",
        "/_wafish/auth/login?returnUrl=" +
          encodeURIComponent(location.pathname),
      ),
    );
    return;
  }
  const mine = (await request("/api/me/")).find((row) => row.event === e.id);
  if (mine) {
    eventPage.append(
      link("View your " + mine.status + " reservation", "/logged-in/events/"),
    );
    return;
  }
  if (!e.seats && !e.waitlist) return;
  const form = element("form");
  field(form, "Confirmation email", "email", "email").maxLength = 254;
  if (e.question)
    field(form, e.question, "answer", "text", "", false).maxLength = 500;
  if (!e.seats)
    form.append(
      element(
        "p",
        "We will reserve a seat for you automatically if one opens.",
      ),
    );
  submitForm(
    form,
    e.seats ? "Reserve a seat" : "Join the waitlist",
    async (values) => {
      await request("/api/me/" + e.id, "POST", {
        email: values.get("email"),
        answer: values.get("answer"),
        joinWaitlist: !e.seats,
      });
      location.assign("/logged-in/events/");
    },
  );
  eventPage.append(form);
}
function download(e) {
  const stamp = (date) =>
    new Date(date)
      .toISOString()
      .replaceAll(/[-:]/g, "")
      .replace(/\.\d{3}/, "");
  const escape = (value) =>
    value
      .replaceAll("\\", "\\\\")
      .replaceAll("\n", "\\n")
      .replaceAll(",", "\\,")
      .replaceAll(";", "\\;")
      .replaceAll("\r", "");
  const lines = [
    "BEGIN:VCALENDAR",
    "VERSION:2.0",
    "PRODID:-//Wafish//Meetup//EN",
    "BEGIN:VEVENT",
    "UID:" + document.body.dataset.edition + "-" + e.event + "@" + location.host,
    "DTSTAMP:" + stamp(Date.now()),
    "DTSTART:" + stamp(e.starts),
    "SUMMARY:" + escape(e.title),
    "LOCATION:" + escape(e.venue),
    "END:VEVENT",
    "END:VCALENDAR",
    "",
  ];
  const href = URL.createObjectURL(
    new Blob([lines.join("\r\n")], { type: "text/calendar" }),
  );
  const a = link("Download", href);
  a.download = e.event + ".ics";
  a.click();
  setTimeout(() => URL.revokeObjectURL(href), 1000);
}
async function myEvents() {
  const rows = await request("/api/me/");
  if (!rows.length)
    privatePage.append(
      element("p", "You have no reservations."),
      link("Browse events", "/events/"),
    );
  for (const e of rows) {
    const article = element("article");
    article.append(
      link(e.title, "/events/" + e.event + "/"),
      element("p", when(e)),
      element(
        "p",
        e.cancelled
          ? "Event cancelled"
          : e.position
            ? "Waitlist position " + e.position
            : "Confirmed",
      ),
    );
    if (!e.cancelled && !e.position)
      article.append(button("Download calendar invitation", () => download(e)));
    if (!e.cancelled)
      article.append(
        button(e.position ? "Leave waitlist" : "Cancel booking", async () => {
          await request("/api/me/" + e.event, "DELETE");
          location.reload();
        }),
      );
    privatePage.append(article);
  }
}
async function account() {
  const session = await currentSession();
  const provider =
    { keycloak: "community demo", google: "Google", github: "GitHub" }[
      session.provider
    ] ?? session.provider;
  privatePage.append(
    element("p", session.name + " · Signed in with " + provider),
    button("Sign out", async () => {
      await request("/_wafish/auth/logout", "POST");
      location.assign("/");
    }),
  );
  if ((await fetch("/api/host/")).ok)
    privatePage.append(link("Manage your events", "/logged-in/host/"));
  if (
    session.provider !== "github" ||
    !session.githubLogin ||
    document.body.dataset.edition !== "developers"
  )
    return;
  privatePage.append(element("h2", "Public repositories"));
  try {
    const response = await fetch(
      "https://api.github.com/users/" +
        encodeURIComponent(session.githubLogin) +
        "/repos?sort=pushed&per_page=10",
      { credentials: "omit" },
    );
    if (!response.ok) throw new Error();
    const list = element("ul");
    for (const repo of await response.json()) {
      const item = element("li");
      item.append(
        link(
          repo.name,
          "https://github.com/" +
            encodeURIComponent(session.githubLogin) +
            "/" +
            encodeURIComponent(repo.name),
        ),
      );
      list.append(item);
    }
    privatePage.append(
      list.childElementCount ? list : element("p", "No public repositories."),
    );
  } catch {
    privatePage.append(
      element("p", "GitHub repositories are temporarily unavailable."),
    );
  }
}
async function host() {
  for (const e of await request("/api/host/")) {
    const article = element("article");
    article.append(
      element("h2", e.title),
      element("p", when(e)),
      element("p", availability(e)),
    );
    const path = "/api/host/" + e.id;
    for (const person of await request(path))
      article.append(
        element(
          "p",
          [person.email, person.status, person.answer]
            .filter(Boolean)
            .join(" · "),
        ),
      );
    if (!e.cancelled) {
      const form = element("form");
      field(form, "Venue", "venue", "text", e.venue).maxLength = 200;
      for (const key of ["starts", "deadline"])
        field(
          form,
          key + " (UTC)",
          key,
          "datetime-local",
          new Date(e[key]).toISOString().slice(0, 16),
        );
      submitForm(form, "Save changes", async (values) => {
        await request(path, "PUT", {
          venue: values.get("venue"),
          starts: values.get("starts") + "Z",
          deadline: values.get("deadline") + "Z",
        });
        location.reload();
      });
      article.append(
        form,
        button("Cancel event", async () => {
          if (!confirm("Cancel this event and notify everyone registered?"))
            return;
          await request(path, "PUT", { cancel: true });
          location.reload();
        }),
      );
    }
    privatePage.append(article);
  }
}
function calendar(events) {
  const view = document.querySelector("#month-view");
  if (!view) return;
  const dates = events.map((event) => ({
    event,
    date: new Intl.DateTimeFormat("sv-SE", {
      year: "numeric",
      month: "2-digit",
      day: "2-digit",
      timeZone: event.zone,
    }).format(new Date(event.starts)),
  }));
  const label = element("label", "Month");
  const input = element("input");
  input.type = "month";
  input.value =
    (
      dates.find((row) => new Date(row.event.starts) >= new Date()) ?? dates[0]
    )?.date.slice(0, 7) ?? new Date().toISOString().slice(0, 7);
  const grid = element("ol");
  grid.className = "month-grid";
  grid.setAttribute("aria-label", "Days of the month");
  label.append(input);
  const weekdays = element("div");
  weekdays.className = "month-grid";
  for (const name of ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"]) {
    weekdays.append(element("span", name));
  }
  view.append(label, weekdays, grid);
  function paint() {
    grid.replaceChildren();
    if (!input.value) return;
    const [year, month] = input.value.split("-").map(Number);
    const length = new Date(Date.UTC(year, month, 0)).getUTCDate();
    const weekday = new Date(Date.UTC(year, month - 1, 1)).getUTCDay();
    for (let day = 1; day <= length; day++) {
      const date = input.value + "-" + String(day).padStart(2, "0");
      const cell = element("li");
      if (day === 1)
        cell.style.gridColumnStart = String(((weekday + 6) % 7) + 1);
      const time = element("time", String(day));
      time.dateTime = date;
      cell.append(time);
      for (const { event } of dates.filter((row) => row.date === date)) {
        cell.append(
          link(
            event.title + (event.cancelled ? " (cancelled)" : ""),
            "/events/" + event.id + "/",
          ),
        );
      }
      grid.append(cell);
    }
  }
  input.oninput = paint;
  paint();
}
async function render() {
  if (privatePage)
    return { account, events: myEvents, host }[privatePage.dataset.private]();
  if (!agenda && !eventPage) return;
  const events = await request("/api/events");
  if (eventPage)
    return showEvent(events.find((e) => e.id === eventPage.dataset.event));
  const upcoming = agenda.dataset.agenda === "upcoming";
  const visible = upcoming
    ? events
        .filter((e) => !e.cancelled && new Date(e.starts) >= new Date())
        .slice(0, 3)
    : events;
  if (!upcoming) calendar(visible);
  let month = "";
  for (const e of visible) {
    const group = new Intl.DateTimeFormat(undefined, {
      month: "long",
      year: "numeric",
      timeZone: e.zone,
    }).format(new Date(e.starts));
    if (!upcoming && month !== group) agenda.append(element("h2", group));
    month = group;
    const article = element("article");
    article.append(
      link(e.title, "/events/" + e.id + "/"),
      element("p", when(e)),
      element("p", availability(e)),
    );
    agenda.append(article);
  }
  if (!visible.length) agenda.append(element("p", "No upcoming events."));
}
render().catch((error) => {
  status.textContent = error.message;
});
