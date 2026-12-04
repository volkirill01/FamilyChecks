import { before, describe, it } from "node:test";
import assert from "node:assert/strict";
import { webcrypto } from "node:crypto";
import { createLocalJWKSet, exportJWK, generateKeyPair, SignJWT, type CryptoKey } from "jose";
import { GoogleAuth } from "../src/google.js";
import { Env, HttpError } from "../src/types.js";

if (!("crypto" in globalThis)) Object.defineProperty(globalThis, "crypto", { value: webcrypto });
let privateKey: CryptoKey, otherKey: CryptoKey, auth: GoogleAuth;
const audience = "demo-familychecks", issuer = "https://example.invalid/issuer/" + audience;
before(async () => {
  const pair = await generateKeyPair("RS256"); privateKey = pair.privateKey;
  otherKey = (await generateKeyPair("RS256")).privateKey;
  const publicKey = await exportJWK(pair.publicKey); publicKey.kid = "test-key";
  auth = new GoogleAuth({ FIREBASE_ISSUER_BASE: "https://example.invalid/issuer" } as Env,
    { project_id: audience, client_email: "", private_key: "", token_uri: "" }, createLocalJWKSet({ keys: [publicKey] }));
});
async function token(overrides: Record<string, unknown> = {}, key = privateKey) {
  const now = Math.floor(Date.now() / 1000);
  return new SignJWT({ sub: "alice", aud: audience, iss: issuer, iat: now, exp: now + 300, auth_time: now, ...overrides })
    .setProtectedHeader({ alg: "RS256", kid: "test-key" }).sign(key);
}
const unauthorized = (error: unknown) => error instanceof HttpError && error.status === 401;
describe("Firebase token verification", () => {
  it("accepts a correctly signed token for the configured project and issuer", async () => assert.equal(await auth.verify(await token()), "alice"));
  it("rejects an expired token", async () => assert.rejects(auth.verify(await token({ exp: Math.floor(Date.now() / 1000) - 120 })), unauthorized));
  it("rejects a token for another project", async () => assert.rejects(auth.verify(await token({ aud: "demo-other" })), unauthorized));
  it("rejects a token from another issuer", async () => assert.rejects(auth.verify(await token({ iss: "https://example.invalid/other" })), unauthorized));
  it("rejects a forged signature", async () => assert.rejects(auth.verify(await token({}, otherKey)), unauthorized));
  it("rejects missing users and future authentication times", async () => {
    await assert.rejects(auth.verify(await token({ sub: "" })), unauthorized);
    await assert.rejects(auth.verify(await token({ auth_time: Math.floor(Date.now() / 1000) + 120 })), unauthorized);
    await assert.rejects(auth.verify(await token({ iat: Math.floor(Date.now() / 1000) + 120 })), unauthorized);
  });
});
