import { GoogleAuth, readAccount } from "./google.js";
import { FirestoreStore } from "./firestore.js";
import { Dependencies, Env, HttpError } from "./types.js";

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), {
  status, headers: { "Content-Type": "application/json", "Cache-Control": "no-store" }
});

async function readBody(request: Request): Promise<string> {
  const reader = request.body?.getReader();
  if (!reader) throw new HttpError(400, "INVALID_REQUEST");
  const chunks: Uint8Array[] = [];
  let size = 0;
  while (true) {
    const item = await reader.read();
    if (item.done) break;
    size += item.value.byteLength;
    if (size > 2048) { await reader.cancel(); throw new HttpError(413, "REQUEST_TOO_LARGE"); }
    chunks.push(item.value);
  }
  const bytes = new Uint8Array(size);
  let position = 0;
  for (const chunk of chunks) { bytes.set(chunk, position); position += chunk.byteLength; }
  try { return new TextDecoder("utf-8", { fatal: true, ignoreBOM: false }).decode(bytes); }
  catch { throw new HttpError(400, "INVALID_REQUEST"); }
}

export function createHandler(dependencies: Dependencies) {
  return async (request: Request): Promise<Response> => {
    let dispatch: { familyId: string; eventId: string; leaseId: string } | undefined;
    try {
      if (new URL(request.url).pathname !== "/notify") return json(404, { error: "NOT_FOUND" });
      if (request.method !== "POST") return json(405, { error: "METHOD_NOT_ALLOWED" });
      const header = request.headers.get("Authorization") ?? "";
      if (!header.startsWith("Bearer ") || header.length > 8192) throw new HttpError(401, "UNAUTHENTICATED");
      const body = await readBody(request);
      let parsed: Record<string, unknown>;
      try { parsed = JSON.parse(body); } catch { throw new HttpError(400, "INVALID_REQUEST"); }
      if (parsed === null || typeof parsed !== "object" || Array.isArray(parsed) ||
          Object.keys(parsed).some(key => !["familyId", "eventId"].includes(key)) ||
          typeof parsed.familyId !== "string" || !/^[a-f0-9]{32}$/.test(parsed.familyId) ||
          typeof parsed.eventId !== "string" || !/^[a-f0-9]{32}$/.test(parsed.eventId)) throw new HttpError(400, "INVALID_REQUEST");
      const { familyId, eventId } = parsed as { familyId: string; eventId: string };
      const uid = await dependencies.verify(header.slice(7));
      const claim = await dependencies.store.claim(familyId, eventId, uid);
      if (claim.cached) return json(200, { accepted: true });
      dispatch = { familyId, eventId, leaseId: claim.leaseId };
      const devices = await dependencies.store.devices(familyId, claim.recipient);
      let accepted = false;
      for (const device of devices) {
        const result = await dependencies.send(device, familyId, eventId);
        if (result === "accepted") accepted = true;
        if (result === "invalid") await dependencies.store.removeDevice(familyId, device.id);
      }
      await dependencies.store.finish(familyId, eventId, claim.leaseId, accepted);
      return json(accepted ? 200 : 202, { accepted });
    } catch (error) {
      if (dispatch) await dependencies.store.finish(dispatch.familyId, dispatch.eventId, dispatch.leaseId, false).catch(() => undefined);
      const known = error instanceof HttpError ? error : new HttpError(503, "RETRY_LATER");
      // Never echo provider responses, credentials, URLs or request tokens.
      return json(known.status, { error: known.code });
    }
  };
}

let cached: { key: string; handler: ReturnType<typeof createHandler> } | undefined;
export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    try {
      if (!cached || cached.key !== env.SERVICE_ACCOUNT_JSON) {
        const auth = new GoogleAuth(env, readAccount(env));
        cached = { key: env.SERVICE_ACCOUNT_JSON, handler: createHandler({
          verify: token => auth.verify(token), store: new FirestoreStore(env, auth),
          send: (device, familyId, eventId) => auth.send(device, familyId, eventId)
        }) };
      }
      return await cached.handler(request);
    } catch { return json(503, { error: "CONFIGURATION_REQUIRED" }); }
  }
};
