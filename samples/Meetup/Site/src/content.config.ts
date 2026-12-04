import { defineCollection, z } from "astro:content";
import { glob } from "astro/loaders";

const community = process.env.Community ?? "FoodClub";
if (!["FoodClub", "DeveloperGroup"].includes(community))
  throw new Error("Unknown community");
const collection = (type: string) =>
  glob({ pattern: "*.md", base: "./src/content/" + community + "/" + type });
const events = defineCollection({
  loader: collection("events"),
  schema: z
    .object({
      id: z.string().regex(/^[a-z][a-z0-9-]+$/),
      title: z.string(),
      venue: z.string(),
      dayOffset: z.number().int().positive().optional(),
      date: z
        .string()
        .regex(/^\d{4}-\d{2}-\d{2}$/)
        .optional(),
      time: z.string().regex(/^([01]\d|2[0-3]):[0-5]\d$/),
      timeZone: z.string(),
      deadlineHours: z.number().int().nonnegative(),
      capacity: z.number().int().positive().nullable(),
      waitlist: z.boolean(),
      seededSeats: z.number().int().nonnegative(),
      question: z.string().default(""),
      host: z.string().min(1),
    })
    .refine(
      (e) => (e.dayOffset === undefined) !== (e.date === undefined),
      "Set either date or dayOffset",
    )
    .refine((e) =>
      e.capacity === null
        ? !e.waitlist && !e.seededSeats
        : e.seededSeats <= e.capacity,
    ),
});
const posts = defineCollection({
  loader: collection("posts"),
  schema: z.object({
    title: z.string(),
    date: z.coerce.date(),
    event: z.string(),
  }),
});
export const collections = { events, posts };
