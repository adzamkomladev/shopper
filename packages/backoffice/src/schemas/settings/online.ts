import * as v from "valibot";

/** The online store's settings: on a box, the Online Orders switch, how its last publish went and what leaves. */
export const onlineSettingsView = v.object({
  box: v.boolean(),
  onlineOrders: v.boolean(),
  /** Units of every product kept back from the online store. */
  buffer: v.number(),
  /** Days a finished online order stays in the cloud before it is deleted. */
  purgeDays: v.number(),
  publishedAt: v.nullable(v.string()),
  error: v.nullable(v.string()),
  /** On a box: what leaves the building while Online Orders is on, field by field, and what never does. */
  residency: v.optional(
    v.object({
      published: v.array(
        v.object({ title: v.string(), fields: v.array(v.tuple([v.string(), v.string()])) }),
      ),
      never: v.array(v.string()),
    }),
  ),
});
export type OnlineSettingsView = v.InferOutput<typeof onlineSettingsView>;

/** The units kept back from the online store, as typed: a whole number from 0 to 10 000. */
export const bufferFormSchema = v.object({
  buffer: v.pipe(
    v.string(),
    v.trim(),
    v.regex(/^\d{1,5}$/, "Enter a whole number, like 2, or 0 to keep nothing back"),
    v.check((text) => Number(text) <= 10_000, "Keep back at most 10 000"),
  ),
});

/** Days a finished online order stays in the cloud, as typed: a whole number from 1 to 365. */
export const purgeFormSchema = v.object({
  purgeDays: v.pipe(
    v.string(),
    v.trim(),
    v.regex(/^\d{1,3}$/, "Enter a whole number of days, like 30"),
    v.check((text) => Number(text) >= 1 && Number(text) <= 365, "Choose from 1 to 365 days"),
  ),
});
