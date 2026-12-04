import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/index.js";
import { Dependencies, HttpError } from "../src/types.js";

const familyId = "a".repeat(32), eventId = "b".repeat(32);
const request = (body: unknown = { familyId, eventId }) => new Request("https://example.invalid/notify", {
  method: "POST", headers: { Authorization: "Bearer test-token" }, body: JSON.stringify(body)
});
function fixture(options: { authError?: boolean; forbidden?: boolean; cached?: boolean; devices?: boolean; send?: "accepted" | "invalid" | "retry" | "error"; rateLimited?: boolean } = {}) {
  const calls = { claims: [] as unknown[][], sends: 0, finishes: [] as unknown[][], removals: [] as string[] };
  const dependencies: Dependencies = {
    verify: async () => { if (options.authError) throw new HttpError(401, "UNAUTHENTICATED"); return "sender"; },
    store: {
      claim: async (...args) => {
        calls.claims.push(args);
        if (options.forbidden) throw new HttpError(403, "FORBIDDEN");
        if (options.rateLimited) throw new HttpError(429, "RATE_LIMITED");
        return { leaseId: "lease", recipient: "recipient", cached: options.cached ?? false };
      },
      devices: async () => options.devices === false ? [] : [{ id: "device", token: "test-device-token", uid: "recipient" }],
      finish: async (...args) => { calls.finishes.push(args); }, removeDevice: async (_, id) => { calls.removals.push(id); }
    },
    send: async () => { calls.sends++; if (options.send === "error") throw new Error("private diagnostic"); return options.send ?? "accepted"; }
  };
  return { calls, handler: createHandler(dependencies) };
}
describe("notification dispatch", () => {
  it("accepts transport without claiming recipient acknowledgment", async () => {
    const { calls, handler } = fixture();
    assert.deepEqual(await (await handler(request())).json(), { accepted: true });
    assert.deepEqual(calls.claims, [[familyId, eventId, "sender"]]);
    assert.deepEqual(calls.finishes, [[familyId, eventId, "lease", true]]);
  });
  it("rejects caller-supplied recipient tokens", async () => {
    const { calls, handler } = fixture();
    assert.equal((await handler(request({ familyId, eventId, token: "untrusted" }))).status, 400);
    assert.equal(calls.claims.length, 0);
  });
  it("rejects forged auth before accessing storage", async () => {
    const { calls, handler } = fixture({ authError: true });
    assert.equal((await handler(request())).status, 401); assert.equal(calls.claims.length, 0);
  });
  it("does not send unauthorized events", async () => {
    const { calls, handler } = fixture({ forbidden: true });
    assert.equal((await handler(request())).status, 403); assert.equal(calls.sends, 0);
  });
  it("does not accept delivery without a registered recipient device", async () => {
    const { handler } = fixture({ devices: false });
    assert.deepEqual(await (await handler(request())).json(), { accepted: false });
  });
  it("uses persisted cooldown status without sending again", async () => {
    const { calls, handler } = fixture({ cached: true });
    assert.equal((await handler(request())).status, 200); assert.equal(calls.sends, 0);
  });
  it("removes unregistered tokens and keeps the operation retryable", async () => {
    const { calls, handler } = fixture({ send: "invalid" });
    assert.deepEqual(await (await handler(request())).json(), { accepted: false });
    assert.deepEqual(calls.removals, ["device"]);
  });
  it("releases failed attempts without exposing provider diagnostics", async () => {
    const { calls, handler } = fixture({ send: "error" });
    const response = await handler(request());
    assert.equal(response.status, 503); assert.ok(!(await response.text()).includes("private diagnostic"));
    assert.deepEqual(calls.finishes, [[familyId, eventId, "lease", false]]);
  });
  it("preserves durable rate-limit responses", async () => {
    const { handler } = fixture({ rateLimited: true }); assert.equal((await handler(request())).status, 429);
  });
  it("rejects oversized requests", async () => {
    const { handler } = fixture(); assert.equal((await handler(request({ familyId, eventId, extra: "x".repeat(3000) }))).status, 413);
  });
});