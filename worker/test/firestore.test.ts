import { afterEach, beforeEach, describe, it, mock } from "node:test";
import assert from "node:assert/strict";
import { webcrypto } from "node:crypto";
import { FirestoreStore } from "../src/firestore.js";
import { Env, HttpError } from "../src/types.js";

if (!("crypto" in globalThis)) Object.defineProperty(globalThis, "crypto", { value: webcrypto });
const familyId = "a".repeat(32), eventId = "b".repeat(32);
const familyPath = `families/${familyId}`, dispatchPath = `${familyPath}/workerDispatch/${eventId}`;
type Fields = Record<string, { stringValue?: string; integerValue?: string; arrayValue?: { values: { stringValue: string }[] } }>;
let documents: Map<string, Fields>, store: FirestoreStore, conflicts: number;
const integer = (value: number) => ({ integerValue: String(value) });
beforeEach(() => {
  conflicts = 0;
  documents = new Map<string, Fields>([
    [familyPath, { members: { arrayValue: { values: [{ stringValue: "alice" }, { stringValue: "bob" }] } } }],
    [`${familyPath}/events/${eventId}`, { authorUid: { stringValue: "alice" } }]
  ]);
  mock.method(globalThis, "fetch", async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input), body = init?.body ? JSON.parse(String(init.body)) : {};
    if (url.endsWith(":beginTransaction")) return Response.json({ transaction: "transaction" });
    if (url.endsWith(":rollback")) return Response.json({});
    if (url.endsWith(":commit")) {
      if (conflicts > 0) { conflicts--; return Response.json({}, { status: 409 }); }
      for (const write of body.writes) documents.set(write.update.name.split("/documents/")[1], write.update.fields);
      return Response.json({});
    }
    const path = new URL(url).pathname.split("/documents/")[1];
    const fields = documents.get(path);
    return fields ? Response.json({ fields }) : Response.json({}, { status: 404 });
  });
  store = new FirestoreStore({ FIRESTORE_ORIGIN: "https://example.invalid" } as Env, {
    account: { project_id: "demo-familychecks", client_email: "", private_key: "", token_uri: "" }, token: async () => "test-token"
  });
});
afterEach(() => mock.restoreAll());
describe("durable notification authorization", () => {
  it("derives the paired recipient from the stored family", async () => {
    const claim = await store.claim(familyId, eventId, "alice");
    assert.equal(claim.recipient, "bob"); assert.equal(claim.cached, false);
    assert.equal(documents.get(dispatchPath)?.leaseId?.stringValue, claim.leaseId);
  });
  it("rejects nonmembers and another member's event", async () => {
    await assert.rejects(store.claim(familyId, eventId, "mallory"), (error: unknown) => error instanceof HttpError && error.status === 403);
    await assert.rejects(store.claim(familyId, eventId, "bob"), (error: unknown) => error instanceof HttpError && error.status === 403);
    assert.equal(documents.has(dispatchPath), false);
  });
  it("rejects an unknown event", async () => {
    await assert.rejects(store.claim(familyId, "c".repeat(32), "alice"), (error: unknown) => error instanceof HttpError && error.status === 403);
  });
  it("prevents concurrent duplicate dispatches through a persisted lease", async () => {
    await store.claim(familyId, eventId, "alice");
    await assert.rejects(store.claim(familyId, eventId, "alice"), (error: unknown) => error instanceof HttpError && error.status === 429);
  });
  it("retries transaction conflicts without accepting a duplicate send", async () => {
    conflicts = 1;
    const claim = await store.claim(familyId, eventId, "alice");
    assert.ok(claim.leaseId); assert.equal(documents.get(dispatchPath)?.attempts?.integerValue, "1");
  });
  it("allows retry after a failed lease expires", async () => {
    const first = await store.claim(familyId, eventId, "alice");
    documents.get(dispatchPath)!.leaseUntil = integer(0);
    const second = await store.claim(familyId, eventId, "alice");
    assert.notEqual(first.leaseId, second.leaseId);
    await store.finish(familyId, eventId, first.leaseId, true);
    assert.equal(documents.get(dispatchPath)?.leaseId?.stringValue, second.leaseId);
    assert.equal(documents.get(dispatchPath)?.lastSent?.integerValue, "0");
  });
  it("keeps successful dispatch cooldown across handler restarts", async () => {
    const claim = await store.claim(familyId, eventId, "alice");
    await store.finish(familyId, eventId, claim.leaseId, true);
    assert.equal((await store.claim(familyId, eventId, "alice")).cached, true);
  });
  it("enforces a persisted per-sender limit", async () => {
    documents.set(`${familyPath}/workerLimits/alice`, { windowStart: integer(Math.floor(Date.now() / 1000)), count: integer(60) });
    await assert.rejects(store.claim(familyId, eventId, "alice"), (error: unknown) => error instanceof HttpError && error.status === 429);
  });
});
