# Two-Phone Android App — Architecture Plan

**Status:** Initial architecture decision / implementation outline  
**Goal:** Two Android phones communicate over the internet, share editable data, and receive event notifications without operating a dedicated server or paying for usage.

## Requirements

- Two Android phones, possibly on different networks.
- .NET MAUI application written in C#.
- Events arrive preferably immediately; ~30 seconds is acceptable as a target, **not a guaranteed delivery SLA**.
- Approximately 30 events/day on two days per two weeks; event and sync transfers generally below 2 MB.
- Database up to ~100 MB locally; both users can edit shared records.
- No constant polling. Sync automatically while apps are open; notify the other phone when an app is closed.
- Notifications may require the user to tap to open the app and process/sync.
- Events survive offline periods, are retried, and remain pending until acknowledged.
- Strictly free-tier services; no dedicated server or paid hosting.

## Technology stack

| Layer | Choice | Role |
|---|---|---|
| Android app | .NET MAUI, C# | UI, app lifecycle, navigation |
| Local persistence | SQLite (e.g. sqlite-net-pcl or EF Core SQLite) | Offline-first records, outbox/inbox, sync checkpoints |
| Cloud data | Firebase Cloud Firestore (Spark/free plan) | Shared documents, durable events, acknowledgments, sync metadata |
| Authentication | Firebase Authentication | Authenticate the two users/devices |
| Push delivery | Firebase Cloud Messaging (FCM) | Notify a phone of new events or pending sync |
| Trusted backend | Cloudflare Workers (Free plan) | Authenticate requests, authorize recipients, send FCM via HTTP v1 |
| Background work | Android WorkManager (where appropriate) | Best-effort retries/reconciliation; not a 30-second polling loop |
| Secrets | Cloudflare Worker secrets | Keep Firebase service-account credentials off devices |
| Optional backup | Google Drive (later) | Backups only; not the live shared database |

**Implementation note:** MAUI Firebase integration on Android may require native Android bindings or a maintained third-party library. Verify compatibility with the selected .NET/MAUI version before implementation. Firestore client access may be via supported SDK/bindings or authenticated REST API; REST does not automatically provide SDK offline caching or real-time listeners, so account for this in the implementation choice.

## External services and setup

1. **Firebase project (Spark plan):** Enable Firestore, Firebase Authentication, and FCM; register the Android application, configure credentials, Firestore Security Rules, and indexes.
2. **Cloudflare account (Workers Free):** Deploy one Worker endpoint for authenticated notification requests. Store Firebase service-account credentials as encrypted Worker secrets; obtain OAuth access tokens and call the FCM HTTP v1 API.
3. **No Firebase Cloud Functions:** Worker takes their place for notification dispatch. No paid Firebase Blaze plan is intended.
4. **No dedicated machine:** Both devices connect to the hosted services over HTTPS.

Verify current free-plan quotas, regional availability, Firebase/Cloudflare policies, and any service-account/FCM requirements before deployment. Keep billing disabled wherever possible; free plans can throttle or reject requests at limits. Zero cost is an architectural target, not a guarantee of service availability.

## Communication flows

### A. Event delivery

1. Phone A commits an event to its **local SQLite outbox** with a globally unique event ID and `Pending` status.
2. When online, A uploads the event to Firestore (or invokes a Worker that validates and writes it). Mark locally as `Uploaded`, but **do not delete**.
3. A calls the Worker with its Firebase ID token and the event ID. The Worker validates authentication, verifies access/recipient, and sends an FCM notification to Phone B. **Never trust an arbitrary target token or event ID without authorization.**
4. If B is open, its live Firestore listener picks up the event. If B is closed, FCM displays a user-visible notification where Android permits; tapping opens the relevant screen.
5. B fetches the event from Firestore, checks its local inbox for the event ID, applies the event **idempotently** in a SQLite transaction, and writes an acknowledgment to Firestore.
6. A observes or fetches the acknowledgment and marks its outbox event `Acknowledged`. Only then may it archive/prune the local payload.
7. If no acknowledgment arrives, show `Awaiting acknowledgment` and a **Retry notification** action. Retry uses the same event ID, not a duplicate event. Do not label the recipient definitively offline based only on missing acknowledgment.

### B. Shared-data synchronization

- Both phones keep their own SQLite database; **never share a live SQLite database file** through Drive or Firestore.
- Represent shared records as Firestore documents and/or an append-only change log; track document versions, operation IDs, authors, and synchronization checkpoints.
- While the app is foregrounded, listen for Firestore changes and apply them to SQLite. Upload locally queued changes on reconnect.
- If the other app is inactive, send an FCM `sync available` notification through the Worker; user tap opens the app and runs sync.
- On launch, resume, reconnect, and manual Sync, reconcile outstanding local and cloud changes.
- Use optimistic concurrency and define a conflict policy for concurrent offline edits. Avoid silently overwriting another user's changes; use field-level merges where safe and a conflict UI otherwise.
- For a ~100 MB local DB, avoid full database uploads; sync only changed records. Check Firestore document size limits (notably 1 MiB per document) and use separate storage for oversized binary content.

## Suggested local tables

- `Records` — application data, record ID, version, timestamps.
- `OutboxEvents` — event ID, recipient, type, payload, created time, upload state, acknowledgment state, retry count.
- `InboxEvents` — processed event IDs and results for deduplication.
- `PendingChanges` — record edits awaiting upload, base version, changed fields.
- `SyncState` — checkpoints, last successful sync, device/user identity.

## Security and reliability rules

- Firestore Security Rules must restrict all data to the intended paired users; never rely only on obscured IDs.
- Verify Firebase ID tokens in the Worker; enforce pairing/authorization and rate limits.
- Keep FCM service-account private keys only in Worker secrets, never in APK or source control.
- Prefer at-least-once delivery with idempotent processing; network delivery and FCM are **not exactly-once**.
- FCM is a **wake-up hint**, not durable event storage. Firestore plus the local outbox are the durable source of truth.
- Android can delay notifications, and notification permission, device battery policy, force-stop, or offline status may prevent prompt delivery. A 30-second bound cannot be guaranteed.
- WorkManager is for best-effort deferred tasks; periodic jobs cannot be used as 30-second polling.
- Handle expired tokens, device reinstall, clock skew, network loss, partial failures, and conflict resolution.

## Suggested implementation phases

1. **Bootstrap:** MAUI Android project, SQLite schema, Firebase project, sign-in, pair the two users.
2. **Offline-first data:** Local CRUD, pending change log, conflict/version model.
3. **Cloud sync:** Firestore document schema, security rules, initial sync, foreground listeners, reconnect reconciliation.
4. **Event protocol:** Local outbox/inbox, Firestore event records, acknowledgments, deduplication, retries.
5. **Notifications:** Cloudflare Worker, Firebase token verification, FCM HTTP v1, Android notification permission and tap navigation.
6. **Hardening:** Offline/online tests, simultaneous edits, duplicate delivery, app termination, stale tokens, security tests, quota monitoring.

## Decisions to finalize before coding

- Actual record schema and event types, including whether events trigger mutations or only notifications.
- Authentication and pairing method for the two users.
- Conflict resolution policy when both edit the same record offline.
- Retention policy for processed events and backups.
- Firestore SDK/bindings versus REST implementation for MAUI Android.
- Whether a ~100 MB database represents actual synchronized data or mostly local/cache content; cloud quotas and document modeling depend on this.

## Fixed application identity

- Android application/package ID: `com.orgos.familyreceipts`. Keep the MAUI `ApplicationId` unchanged after registering the Android app in Firebase. If it ever must change, register a new Android app entry in Firebase.

**Architecture summary:** `.NET MAUI + SQLite (each phone) ↔ Firestore (shared data and event queue)`, with `Cloudflare Worker → FCM → Android notification` for alerting the other phone. No Google Drive dependency, Firebase Cloud Functions, permanent background listener, or dedicated server.
