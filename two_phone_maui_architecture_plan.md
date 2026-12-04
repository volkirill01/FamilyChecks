# Family Checks — Architecture Plan

**Status:** Initial architecture decision / implementation outline  
**Goal:** Provide a useful fully local single-user app by default, with an optional account and family mode that synchronizes editable data between two Android phones and can notify the other phone, without operating a dedicated server or paying for usage.

## Requirements

- One person can use the app on one phone without creating an account, connecting to the internet, or using external services.
- Two Android phones, possibly on different networks, can optionally connect through accounts and share editable family data.
- .NET MAUI application written in C#.
- Events arrive preferably immediately; ~30 seconds is acceptable as a target, **not a guaranteed delivery SLA**.
- Approximately 30 events/day on two days per two weeks; event and sync transfers generally below 2 MB.
- Database up to ~100 MB locally; in family mode both users can edit shared records.
- Local mode stores and operates on device only. Signing in and family pairing are optional and can be started later from Settings.
- When a local user joins a family, preserve and merge their existing local records with the family's existing records and the other member's data; do not silently replace either dataset.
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
| Authentication | Firebase Authentication (optional) | Authenticate users/devices only when enabling family sync |
| Push delivery | Firebase Cloud Messaging (FCM) | Notify a phone of new events or pending sync |
| Trusted backend | Cloudflare Workers (Free plan) | Authenticate requests, authorize recipients, send FCM via HTTP v1 |
| Background work | Android WorkManager (where appropriate) | Best-effort retries/reconciliation; not a 30-second polling loop |
| Secrets | Cloudflare Worker secrets | Keep Firebase service-account credentials off devices |
| Optional backup | Google Drive (later) | Backups only; not the live shared database |

**Implementation note:** MAUI Firebase integration on Android may require native Android bindings or a maintained third-party library. Verify compatibility with the selected .NET/MAUI version before implementation. Firestore client access may be via supported SDK/bindings or authenticated REST API; REST does not automatically provide SDK offline caching or real-time listeners, so account for this in the implementation choice.

## App modes, onboarding, and navigation

### App modes

- **Local mode:** The app uses the device's SQLite database and has no account requirement. Checks, reports, and settings that do not require sharing remain available offline. No Firebase, Firestore, FCM, Cloudflare Worker, or other external service is contacted in this mode.
- **Family mode:** A user signs in or creates an account, then creates an invitation or joins a family with an invitation code. The app synchronizes the family's shared records through Firestore and uses the notification flow described below where available.
- Mode is a property of the local app profile. After the initial choice, opening the app returns to Home; do not ask the user to choose a mode on every launch. A user can opt into family mode later from Settings.
- The first-run welcome screen offers **«Войти»** and **«Продолжить без входа»**. The latter opens local mode and then Home. If the user chooses sign-in, authenticate and then open Home whether or not the account is paired. An authenticated but unpaired user can use the app locally and find invite/join actions in Settings; only enable family sync after family membership is confirmed. The same sign-in and pairing actions remain available later from Settings.
- All user-facing app text, including tab labels, accessibility text, errors, and notifications, is in Russian.

### Main tabs

After entering either local or family mode, show four primary tabs. Use the following Russian labels in the app UI:

| Tab | Russian label | Proposed content |
|---|---|---|
| Home | **Главная** | A concise overview: spending total for the selected/current period, recent checks, and shortcuts to add a check or open the full list. In family mode, include connection/sync status and the last successful sync; in local mode, omit cloud status. |
| Checks | **Чеки** | List, create, view, and edit checks. Suggested list details are date, store, total, and author where relevant. A check may contain line items, quantity, price, and notes. Provide date/store filters and an empty state with an add action. Exact fields and category taxonomy remain subject to the record-schema decision. |
| Reports | **Отчёты** | Spending totals and breakdowns by period, store, and (if categorized) category, with a period selector and comparisons. Reports use the records stored locally and therefore work in local mode; family mode includes the merged shared dataset after sync. |
| Settings | **Настройки** | Account and mode status, family membership and invite/join actions, manual sync and sync status in family mode, and sign-in/create-account actions in local mode. Include sign-out and app preferences. Explain that signing out should not delete local records. |

The existing sign-in and pairing experience is currently implemented in `MainPage`; treat it as the welcome/account setup flow rather than the long-term Home tab. All content pages must inherit from `ThemedContentPage` and use the shared page template and theme resources.

### Moving from local mode to family mode

1. From Settings, a local user chooses to sign in or create an account, then creates or accepts a family invitation. A user who already signed in can start or finish pairing there as well.
2. Keep the local SQLite data intact while authentication and pairing happen. A failed sign-in, invite, or network request must leave the user able to continue using local mode.
3. Once family membership is confirmed, fetch the existing family's records and merge them with the device's local records. Both the joining user's local data and the other member's existing data must survive.
4. Upload local-only records as new family records, and apply remote-only records locally. Use stable globally unique record IDs and idempotent operations so retrying the merge cannot create duplicates.
5. For an ID present on both sides, compare versions/change history and apply the defined conflict policy. Do not silently overwrite edits. Preserve a conflict or ask the user when an automatic field-level merge is unsafe.
6. Keep a migration/merge checkpoint so interrupted transfers resume safely. Mark a local record synchronized only after the remote write is confirmed; retain local data regardless of network failures.
7. Do not automatically deduplicate two different IDs just because their visible fields look alike. If duplicate checks are suspected, make review/merge a user-directed operation.

The first family merge policy needs to be implemented as a safe initial sync, distinct from ongoing concurrent-edit conflict resolution. Signing out or temporarily losing connectivity must not erase local records. Whether shared family records remain available as a local cached copy after sign-out must be specified in the sign-out behavior before implementation.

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

- `LocalProfiles` — local app profile/mode and creation metadata; usable without authentication.
- `Records` — checks and related application data, stable record ID, origin/profile, version, timestamps, and optional family/sync metadata.
- `OutboxEvents` — event ID, recipient, type, payload, created time, upload state, acknowledgment state, retry count.
- `InboxEvents` — processed event IDs and results for deduplication.
- `PendingChanges` — record edits awaiting upload, base version, changed fields.
- `SyncState` — checkpoints, last successful sync, device/user identity.
- `MergeState` (or equivalent sync metadata) — family merge ID, per-dataset cursor/checkpoint, and completion state so initial merge is resumable and idempotent.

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

1. **Local foundation and onboarding:** SQLite schema, first-run choice (sign-in or continue without sign-in), persistent local profile, Home and five-tab navigation, local check CRUD, and reports that work offline.
2. **Optional family setup:** Firebase project, account creation/sign-in, invitation pairing, and Settings entry points. Local app use must not depend on completing this phase.
3. **Safe initial merge and offline-first data:** Stable record identity, local change log, family initial merge, resumable checkpoints, conflict/version model, and user-visible resolution for unsafe conflicts.
4. **Cloud sync:** Firestore document schema, security rules, foreground listeners, reconnect reconciliation, and manual sync.
5. **Event protocol:** Local outbox/inbox, Firestore event records, acknowledgments, deduplication, retries.
6. **Notifications:** Cloudflare Worker, Firebase token verification, FCM HTTP v1, Android notification permission and tap navigation.
7. **Hardening:** Local-only operation without network, offline/online transitions, initial merge retries, simultaneous edits, duplicate delivery, app termination, stale tokens, security tests, quota monitoring.

## Decisions to finalize before coding

- Actual record schema and event types, including whether events trigger mutations or only notifications.
- Account recovery and pairing method for the two users; the app itself remains usable without either.
- Exact check/line-item schema and category taxonomy required for reports.
- Conflict resolution policy when both edit the same record offline, including whether to keep revisions or present a resolution screen.
- Sign-out behavior for family records cached on the device, and whether users can unlink a family.
- Whether notifications and shared editing are both required for the first family release.
- Retention policy for processed events and backups.
- Firestore SDK/bindings versus REST implementation for MAUI Android.
- Whether a ~100 MB database represents actual synchronized data or mostly local/cache content; cloud quotas and document modeling depend on this.

## Fixed application identity

- Android application/package ID: `com.orgos.familyreceipts`. Keep the MAUI `ApplicationId` unchanged after registering the Android app in Firebase. If it ever must change, register a new Android app entry in Firebase.

## Product synchronization milestone

Products now have stable UUIDs, names, extension-free icon filenames and one optional `tags` list. Icons also use one `tags` list for all languages. SQLite schema 4 migrates the older split tag arrays and preserves queued operation IDs. Icon metadata stays in SQLite; original SVG revisions stay in private persistent files and restore from family history after reinstall. Product icons are bundled from `Resources/UserIcons`; `Resources/Icons` contains shared UI artwork.

The product/icon editors, native SVG import, tag search, durable outbox/inbox, initial merge, Firestore publication and acknowledgment path are implemented. Conflicts resolve by the latest server-accepted snapshot, including edits versus deletion. Cloudflare Worker dispatch and Android FCM integration are implemented; live push acceptance still requires deploying the Worker with its private credentials and configuring both phones. See `docs/SYNC_SETUP.md` for deployment and testing.

**Architecture summary:** Local mode is `.NET MAUI + SQLite` with no account or external-service dependency. Optional family mode adds `Firebase Authentication + Firestore` for paired users' shared records and event queue, with `Cloudflare Worker → FCM → Android notification` for alerting the other phone. Each phone keeps its own SQLite database; initial family setup merges local and existing family data safely. No Google Drive dependency for live data, Firebase Cloud Functions, permanent background listener, or dedicated server.
