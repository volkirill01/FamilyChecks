export interface Env {
  SERVICE_ACCOUNT_JSON: string;
  FIRESTORE_ORIGIN: string;
  FCM_ORIGIN: string;
  FIREBASE_JWKS_URL: string;
  FIREBASE_ISSUER_BASE: string;
  GOOGLE_OAUTH_SCOPES: string;
}
export interface Account { project_id: string; client_email: string; private_key: string; token_uri: string }
export interface Device { id: string; token: string; uid: string }
export interface Claim { leaseId: string; recipient: string; cached: boolean }
export class HttpError extends Error {
  constructor(public status: number, public code: string) { super(code); }
}
export interface NotificationStore {
  claim(familyId: string, eventId: string, uid: string): Promise<Claim>;
  devices(familyId: string, uid: string): Promise<Device[]>;
  finish(familyId: string, eventId: string, leaseId: string, accepted: boolean): Promise<void>;
  removeDevice(familyId: string, deviceId: string): Promise<void>;
}
export interface Dependencies {
  verify(token: string): Promise<string>;
  store: NotificationStore;
  send(device: Device, familyId: string, eventId: string): Promise<"accepted" | "invalid" | "retry">;
}
