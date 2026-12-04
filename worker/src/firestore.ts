import { GoogleAuth } from "./google.js";
import { Claim, Device, Env, HttpError, NotificationStore } from "./types.js";

type Scalar = string | number | boolean;
interface Value { stringValue?: string; integerValue?: string; booleanValue?: boolean; arrayValue?: { values?: Value[] } }
interface Document { name: string; fields: Record<string, Value> }
const value = (entry: Value | undefined): Scalar | Scalar[] | undefined => entry?.stringValue ??
  (entry?.integerValue !== undefined ? Number(entry.integerValue) : entry?.booleanValue ?? entry?.arrayValue?.values?.map(v => value(v) as Scalar));
function fields(data: Record<string, Scalar>): Record<string, Value> {
  return Object.fromEntries(Object.entries(data).map(([key, v]) => [key, typeof v === "string" ? { stringValue: v }
    : typeof v === "boolean" ? { booleanValue: v } : { integerValue: String(v) }]));
}

export class FirestoreStore implements NotificationStore {
  private readonly root;
  private readonly resource;
  constructor(env: Env, private auth: Pick<GoogleAuth, "account" | "token">) {
    this.resource = `projects/${auth.account.project_id}/databases/(default)/documents`;
    this.root = env.FIRESTORE_ORIGIN.replace(/\/$/, "") + "/v1/" + this.resource;
  }
  private async request(path: string, method = "GET", body?: unknown): Promise<unknown> {
    const response = await fetch(this.root + path, {
      method, headers: { Authorization: "Bearer " + await this.auth.token(), "Content-Type": "application/json" },
      body: body === undefined ? undefined : JSON.stringify(body)
    });
    if (response.status === 404) return null;
    if (!response.ok) throw new HttpError(response.status === 409 ? 409 : 503, "STORE_UNAVAILABLE");
    if (response.status === 204) return null;
    return await response.json();
  }
  private get(path: string, transaction?: string): Promise<Document | null> {
    return this.request("/" + path + (transaction ? "?transaction=" + encodeURIComponent(transaction) : "")) as Promise<Document | null>;
  }
  private write(path: string, data: Record<string, Scalar>) {
    return { update: { name: this.resource + "/" + path, fields: fields(data) } };
  }
  private async transaction<T>(body: (id: string) => Promise<{ result: T; writes: ReturnType<FirestoreStore["write"]>[] }>): Promise<T> {
    for (let attempt = 0; attempt < 4; attempt++) {
      const started = await this.request(":beginTransaction", "POST", {}) as { transaction: string };
      try {
        const { result, writes } = await body(started.transaction);
        if (writes.length) await this.request(":commit", "POST", { transaction: started.transaction, writes });
        else await this.request(":rollback", "POST", { transaction: started.transaction });
        return result;
      } catch (error) {
        await this.request(":rollback", "POST", { transaction: started.transaction }).catch(() => undefined);
        if (!(error instanceof HttpError) || error.status !== 409 || attempt === 3) throw error;
      }
    }
    throw new HttpError(503, "STORE_UNAVAILABLE");
  }
  async claim(familyId: string, eventId: string, uid: string): Promise<Claim> {
    const familyPath = `families/${familyId}`;
    return this.transaction<Claim>(async transaction => {
      const [family, event, dispatch, rate] = await Promise.all([
        this.get(familyPath, transaction), this.get(`${familyPath}/events/${eventId}`, transaction),
        this.get(`${familyPath}/workerDispatch/${eventId}`, transaction), this.get(`${familyPath}/workerLimits/${uid}`, transaction)
      ]);
      const members = value(family?.fields.members);
      if (!Array.isArray(members) || members.length !== 2 || !members.includes(uid) || value(event?.fields.authorUid) !== uid)
        throw new HttpError(403, "FORBIDDEN");
      const recipient = members.find(member => member !== uid);
      if (typeof recipient !== "string") throw new HttpError(403, "FORBIDDEN");
      const now = Math.floor(Date.now() / 1000);
      const lastSent = Number(value(dispatch?.fields.lastSent) ?? 0);
      if (lastSent > now - 60) return { result: { leaseId: "", recipient, cached: true }, writes: [] };
      if (Number(value(dispatch?.fields.leaseUntil) ?? 0) > now) throw new HttpError(429, "RETRY_LATER");
      const windowStart = Number(value(rate?.fields.windowStart) ?? 0);
      const count = windowStart > now - 60 ? Number(value(rate?.fields.count) ?? 0) : 0;
      if (count >= 60) throw new HttpError(429, "RATE_LIMITED");
      const leaseId = crypto.randomUUID();
      return { result: { leaseId, recipient, cached: false }, writes: [
        this.write(`${familyPath}/workerDispatch/${eventId}`, { leaseId, leaseUntil: now + 30, lastSent, attempts: Number(value(dispatch?.fields.attempts) ?? 0) + 1 }),
        this.write(`${familyPath}/workerLimits/${uid}`, { windowStart: windowStart > now - 60 ? windowStart : now, count: count + 1 })
      ] };
    });
  }
  async devices(familyId: string, uid: string): Promise<Device[]> {
    const response = await this.request(`/families/${familyId}:runQuery`, "POST", { structuredQuery: {
      from: [{ collectionId: "devices" }], where: { compositeFilter: { op: "AND", filters: [
        { fieldFilter: { field: { fieldPath: "uid" }, op: "EQUAL", value: { stringValue: uid } } },
        { fieldFilter: { field: { fieldPath: "enabled" }, op: "EQUAL", value: { booleanValue: true } } }
      ] } }, limit: 8
    } }) as { document?: Document }[];
    return response.filter(row => row.document).map(row => ({
      id: row.document!.name.split("/").at(-1)!, token: String(value(row.document!.fields.token)), uid
    }));
  }
  async finish(familyId: string, eventId: string, leaseId: string, accepted: boolean): Promise<void> {
    const path = `families/${familyId}/workerDispatch/${eventId}`;
    await this.transaction(async transaction => {
      const dispatch = await this.get(path, transaction);
      if (value(dispatch?.fields.leaseId) !== leaseId) return { result: undefined, writes: [] };
      return { result: undefined, writes: [this.write(path, {
        leaseId, leaseUntil: 0, lastSent: accepted ? Math.floor(Date.now() / 1000) : Number(value(dispatch?.fields.lastSent) ?? 0),
        attempts: Number(value(dispatch?.fields.attempts) ?? 1)
      })] };
    });
  }
  async removeDevice(familyId: string, deviceId: string): Promise<void> {
    await this.request(`/families/${familyId}/devices/${deviceId}`, "DELETE");
  }
}
