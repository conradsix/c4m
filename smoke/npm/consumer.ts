import type { PreviewTokenClaims } from "@conradsix/c4m-preview/server";

import assert from "node:assert/strict";
import { readFileSync, realpathSync } from "node:fs";
import { resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";

import { Api } from "@conradsix/c4m-client";
import { createPreviewProtocol, PREVIEW_PROTOCOL_VERSION } from "@conradsix/c4m-preview";
import { signPreviewToken, verifyPreviewToken } from "@conradsix/c4m-preview/server";
import { defineBlock, defineCatalogue, EmptyActionV1Schema } from "@conradsix/c4m-schema";
import { z } from "zod";

for (const name of ["c4m-schema", "c4m-client", "c4m-preview"]) {
  const entry = import.meta.resolve(`@conradsix/${name}`);
  assert.ok(realpathSync(fileURLToPath(entry)).startsWith(`${resolve("node_modules")}${sep}`));
  const metadata: { version: string } = JSON.parse(
    readFileSync(new URL("../package.json", entry), "utf8"),
  );
  assert.equal(metadata.version, process.env.C4M_PACKAGE_VERSION);
}

const Note = z.object({
  __typename: z.literal("note"),
  __version: z.literal(1),
  text: z.string().min(1),
});
const catalogue = defineCatalogue([defineBlock("note", { baseline: Note })]);
assert.equal(
  catalogue.Block.parse({ __typename: "note", __version: 1, text: "Installed" }).text,
  "Installed",
);

const protocol = createPreviewProtocol({
  block: catalogue.Current,
  menuAction: EmptyActionV1Schema,
});
const sessionId = "019a3a3c-0b8e-7c7d-9d1e-2f3a4b5c6d80";
assert.ok(
  protocol.MenuPreviewReadyMessageSchema.safeParse({
    type: protocol.messageTypes.menuReady,
    protocolVersion: PREVIEW_PROTOCOL_VERSION,
    sessionId,
  }).success,
);

const claims: PreviewTokenClaims = {
  kind: "menu",
  sessionId,
  path: "/consumer",
  expiresAt: Date.now() + 60_000,
};
const secret = "c4m-package-consumer-preview-secret";
const token = signPreviewToken(claims, secret);
assert.deepEqual(verifyPreviewToken(token, secret), claims);
assert.equal(verifyPreviewToken(token, `${secret}-wrong`), undefined);

const client = new Api({
  baseUrl: "https://cms.example.test",
  customFetch: async (input): Promise<Response> => {
    const url = new URL(String(input));
    assert.equal(url.pathname, "/pages/by-path");
    assert.equal(url.searchParams.get("path"), "/consumer");
    return new Response(JSON.stringify({ pageId: sessionId }), {
      headers: { "Content-Type": "application/json" },
    });
  },
});
assert.equal((await client.pages.getPageByPath({ path: "/consumer" })).data.pageId, sessionId);

// A method without a response body still parses a JSON error body, and leaves the error empty on success.
const problem = {
  statusCode: 400,
  message: "One or more errors occurred!",
  errors: { generalErrors: ["SEO title is required before publishing."] },
};
const publication = { expectedCurrentPageVersionId: sessionId, expectedIsPublished: false };
const rejecting = new Api({
  baseUrl: "https://cms.example.test",
  customFetch: async (): Promise<Response> =>
    new Response(JSON.stringify(problem), {
      status: 400,
      headers: { "Content-Type": "application/problem+json" },
    }),
});
const rejected: unknown = await rejecting.pages.publishPage(sessionId, publication).then(
  () => assert.fail("publishPage should reject a 400"),
  (response: unknown) => response,
);
assert.deepEqual((rejected as { error: unknown }).error, problem);
const accepting = new Api({
  baseUrl: "https://cms.example.test",
  customFetch: async (): Promise<Response> => new Response(null, { status: 204 }),
});
assert.equal((await accepting.pages.unpublishPage(sessionId, publication)).error, null);

// A method with a response body answers 204 for a folder, and has no body to read then.
const folder = await accepting.pages.updatePageDetails(sessionId, { slug: "guides", version: 1 });
assert.equal(folder.status, 204);
assert.equal(folder.data, null);
assert.equal(folder.error, null);
console.log(`Installed C4M npm packages ${process.env.C4M_PACKAGE_VERSION} passed.`);
