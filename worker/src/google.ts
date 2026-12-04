import { createRemoteJWKSet, importPKCS8, jwtVerify, SignJWT, type JWTVerifyGetKey } from "jose";
import { Account, Device, Env, HttpError } from "./types.js";

export function readAccount(env: Env): Account {
  try {
    const account = JSON.parse(env.SERVICE_ACCOUNT_JSON) as Account;
    if (!account.project_id || !account.client_email || !account.private_key || !account.token_uri ||
        !env.GOOGLE_OAUTH_SCOPES || !env.FIRESTORE_ORIGIN || !env.FCM_ORIGIN || !env.FIREBASE_ISSUER_BASE || !env.FIREBASE_JWKS_URL)
      throw new Error();
    for (const url of [account.token_uri, env.FIRESTORE_ORIGIN, env.FCM_ORIGIN, env.FIREBASE_ISSUER_BASE, env.FIREBASE_JWKS_URL])
      if (new URL(url).protocol !== "https:") throw new Error();
    return account;
  } catch { throw new HttpError(503, "CONFIGURATION_REQUIRED"); }
}

export class GoogleAuth {
  private access?: { token: string; until: number };
  private obtaining?: Promise<string>;
  private readonly jwks: JWTVerifyGetKey;
  constructor(private env: Env, public account: Account, keys?: JWTVerifyGetKey) {
    this.jwks = keys ?? createRemoteJWKSet(new URL(env.FIREBASE_JWKS_URL));
  }
  async verify(token: string): Promise<string> {
    try {
      const { payload } = await jwtVerify(token, this.jwks, {
        algorithms: ["RS256"], audience: this.account.project_id,
        issuer: this.env.FIREBASE_ISSUER_BASE.replace(/\/$/, "") + "/" + this.account.project_id,
        clockTolerance: 30, requiredClaims: ["sub", "iat", "exp", "auth_time"]
      });
      if (!payload.sub || payload.sub.length > 128 || typeof payload.auth_time !== "number" || payload.auth_time > Date.now() / 1000 + 30 ||
          typeof payload.iat !== "number" || payload.iat > Date.now() / 1000 + 30)
        throw new Error();
      return payload.sub;
    } catch { throw new HttpError(401, "UNAUTHENTICATED"); }
  }
  async token(): Promise<string> {
    if (this.access && this.access.until > Date.now()) return this.access.token;
    if (this.obtaining) return this.obtaining;
    this.obtaining = this.obtain();
    try { return await this.obtaining; } finally { this.obtaining = undefined; }
  }
  private async obtain(): Promise<string> {
    const key = await importPKCS8(this.account.private_key, "RS256");
    const assertion = await new SignJWT({ scope: this.env.GOOGLE_OAUTH_SCOPES })
      .setProtectedHeader({ alg: "RS256", typ: "JWT" }).setIssuer(this.account.client_email)
      .setSubject(this.account.client_email).setAudience(this.account.token_uri)
      .setIssuedAt().setExpirationTime("1h").sign(key);
    const response = await fetch(this.account.token_uri, {
      method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({ grant_type: "urn:ietf:params:oauth:grant-type:jwt-bearer", assertion })
    });
    if (!response.ok) throw new HttpError(503, "TOKEN_UNAVAILABLE");
    const data = await response.json() as { access_token?: string; expires_in?: number };
    if (!data.access_token) throw new HttpError(503, "TOKEN_UNAVAILABLE");
    this.access = { token: data.access_token, until: Date.now() + (Math.max(120, data.expires_in ?? 3600) - 60) * 1000 };
    return data.access_token;
  }
  async send(device: Device, familyId: string, eventId: string): Promise<"accepted" | "invalid" | "retry"> {
    const response = await fetch(`${this.env.FCM_ORIGIN.replace(/\/$/, "")}/v1/projects/${this.account.project_id}/messages:send`, {
      method: "POST", headers: { Authorization: "Bearer " + await this.token(), "Content-Type": "application/json" },
      body: JSON.stringify({ message: {
        token: device.token,
        notification: { title: "Семейные чеки", body: "Есть изменения семейных данных. Откройте приложение для синхронизации." },
        data: { familyId, eventId, recipientUid: device.uid, is_silent_in_foreground: "true" },
        android: { priority: "HIGH", ttl: "86400s", collapse_key: "family-sync", notification: { channel_id: "family_changes", tag: "family-sync" } }
      } })
    });
    if (response.ok) return "accepted";
    const data = await response.json() as { error?: { details?: { errorCode?: string }[] } };
    return data.error?.details?.some(detail => detail.errorCode === "UNREGISTERED") ? "invalid" : "retry";
  }
}
