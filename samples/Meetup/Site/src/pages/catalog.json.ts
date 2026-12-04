import { getCollection } from "astro:content";
export async function GET() {
  const events = await getCollection("events");
  const ids = new Set(events.map((e) => e.data.id));
  if (events.length !== ids.size) throw new Error("Duplicate event ID");
  for (const post of await getCollection("posts")) {
    if (!ids.has(post.data.event))
      throw new Error("Unknown event in " + post.id);
  }
  return Response.json(events.map((e) => e.data));
}
