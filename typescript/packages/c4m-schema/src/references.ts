import { z } from "zod";

const ImageRefSchema = z.object({
  __typename: z.literal("image-ref"),
  id: z.uuid(),
});

// Any other file, such as a video or a PDF. The host's asset resolver describes it to readers.
const AssetRefSchema = z.object({
  __typename: z.literal("asset-ref"),
  id: z.uuid(),
});

const PageRefSchema = z.object({
  __typename: z.literal("page-ref"),
  id: z.uuid(),
});

const ResourceRefSchema = z.union([ImageRefSchema, AssetRefSchema, PageRefSchema]);

type ImageRef = z.infer<typeof ImageRefSchema>;
type AssetRef = z.infer<typeof AssetRefSchema>;
type PageRef = z.infer<typeof PageRefSchema>;
type ResourceRef = z.infer<typeof ResourceRefSchema>;

export { AssetRefSchema, ImageRefSchema, PageRefSchema, ResourceRefSchema };

export type { AssetRef, ImageRef, PageRef, ResourceRef };
