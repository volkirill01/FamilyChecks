import { after, before, beforeEach, test } from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { initializeTestEnvironment, assertSucceeds, assertFails } from "@firebase/rules-unit-testing";
import { doc, getDoc, getDocs, collection, setDoc, updateDoc, deleteDoc, writeBatch, serverTimestamp } from "firebase/firestore";

let environment;
const family = "a".repeat(32), product = "b".repeat(32), event = "c".repeat(32);
before(async () => {
  if (!process.env.FIRESTORE_EMULATOR_HOST) throw new Error("Run through the Firestore emulator; production access is forbidden.");
  environment = await initializeTestEnvironment({ projectId: "demo-familychecks", firestore: { rules: await readFile("../../firestore.rules", "utf8") } });
});
beforeEach(async () => {
  await environment.clearFirestore();
  await environment.withSecurityRulesDisabled(async context => {
    await setDoc(doc(context.firestore(), "families", family), { members: ["alice", "bob"], createdBy: "alice" });
  });
});
after(async () => await environment?.cleanup());
const db = (uid) => environment.authenticatedContext(uid).firestore();
function publication(database, sequence = 1, eventId = event, name = "Молоко", deleted = false, tags = ["молочное", "dairy"]) {
  const batch = writeBatch(database), root = `families/${family}`;
  batch.set(doc(database, root + "/sync/state"), { sequence, eventId });
  batch.set(doc(database, root + "/events/" + eventId), { sequence, kind: "product", entityId: product, authorUid: "alice", name, icon: "square-list-svgrepo-com", tags, deleted, createdAt: serverTimestamp() });
  batch.set(doc(database, root + "/products/" + product), { id: product, sequence, eventId, authorUid: "alice", name, icon: "square-list-svgrepo-com", tags, deleted });
  return batch;
}
test("atomic product publication is readable by the paired member", async () => {
  await assertSucceeds(publication(db("alice")).commit());
  const received = await assertSucceeds(getDoc(doc(db("bob"), `families/${family}/products/${product}`)));
  assert.equal(received.data().name, "Молоко");
  assert.deepEqual(received.data().tags, ["молочное", "dairy"]);
});
test("cross family and unauthenticated reads fail", async () => {
  await publication(db("alice")).commit();
  await assertFails(getDoc(doc(db("mallory"), `families/${family}/products/${product}`)));
  await assertFails(getDocs(collection(environment.unauthenticatedContext().firestore(), `families/${family}/events`)));
});
test("product tags may be empty but must be a bounded list matching the event", async () => {
  await assertSucceeds(publication(db("alice"), 1, event, "Молоко", false, []).commit());
  await assertFails(publication(db("alice"), 2, "d".repeat(32), "Молоко", false, "dairy").commit());
  await assertFails(publication(db("alice"), 2, "d".repeat(32), "Молоко", false, Array(49).fill("tag")).commit());
  const database = db("alice"), batch = publication(database, 2, "d".repeat(32));
  batch.update(doc(database, `families/${family}/products/${product}`), { tags: ["different"] });
  await assertFails(batch.commit());
});
test("counter, canonical record, and immutable event cannot be written independently", async () => {
  const database = db("alice");
  await assertFails(setDoc(doc(database, `families/${family}/sync/state`), { sequence: 1, eventId: event }));
  await assertFails(setDoc(doc(database, `families/${family}/products/${product}`), { id: product, name: "Orphan", icon: "bag-shopping-svgrepo-com", deleted: false, sequence: 1, eventId: event, authorUid: "alice" }));
});
test("sequence cannot skip and history cannot be changed or deleted", async () => {
  await assertFails(publication(db("alice"), 2).commit());
  await publication(db("alice")).commit();
  await assertFails(updateDoc(doc(db("alice"), `families/${family}/events/${event}`), { name: "Changed" }));
  await assertFails(deleteDoc(doc(db("alice"), `families/${family}/products/${product}`)));
});
test("latest accepted product edit and tombstone replace the canonical snapshot", async () => {
  await publication(db("alice")).commit();
  await assertSucceeds(publication(db("alice"), 2, "d".repeat(32), "Кефир", true).commit());
  assert.equal((await getDoc(doc(db("bob"), `families/${family}/products/${product}`))).data().deleted, true);
});
test("a receiver alone can advance its acknowledgment, only up to committed history", async () => {
  await publication(db("alice")).commit();
  const ack = `families/${family}/acknowledgments/bob`;
  await assertFails(setDoc(doc(db("alice"), ack), { sequence: 1, updatedAt: serverTimestamp() }));
  await assertFails(setDoc(doc(db("bob"), ack), { sequence: 2, updatedAt: serverTimestamp() }));
  await assertSucceeds(setDoc(doc(db("bob"), ack), { sequence: 1, updatedAt: serverTimestamp() }));
  await publication(db("alice"), 2, "d".repeat(32)).commit();
  await setDoc(doc(db("bob"), ack), { sequence: 2, updatedAt: serverTimestamp() });
  await assertFails(setDoc(doc(db("bob"), ack), { sequence: 1, updatedAt: serverTimestamp() }));
});
test("device tokens cannot be listed or overwritten by another member", async () => {
  const path = `families/${family}/devices/alice_installation`;
  await assertSucceeds(setDoc(doc(db("alice"), path), { uid: "alice", token: "test-token", enabled: true, updatedAt: serverTimestamp() }));
  await assertFails(getDoc(doc(db("bob"), path)));
  await assertFails(getDocs(collection(db("alice"), `families/${family}/devices`)));
  await assertFails(setDoc(doc(db("bob"), path), { uid: "bob", token: "test-other-token", enabled: true, updatedAt: serverTimestamp() }));
});
test("clients cannot access Worker lease or rate-limit documents", async () => {
  await assertFails(setDoc(doc(db("alice"), `families/${family}/workerDispatch/${event}`), { lastSent: 0 }));
  await assertFails(getDocs(collection(db("bob"), `families/${family}/workerLimits`)));
});
function iconPublication(database, sequence, eventId, hash, deleted = false, includeAsset = true) {
  const batch = writeBatch(database), filename = "custom_icon";
  const metadata = { hash, tags: ["тест", "test"], deleted };
  batch.set(doc(database, `families/${family}/sync/state`), { sequence, eventId });
  batch.set(doc(database, `families/${family}/events/${eventId}`), { sequence, kind: "icon", entityId: filename, authorUid: "alice", createdAt: serverTimestamp(), ...metadata });
  batch.set(doc(database, `families/${family}/icons/${filename}`), { sequence, eventId, authorUid: "alice", filename, ...metadata });
  if (includeAsset) batch.set(doc(database, `families/${family}/iconAssets/${hash}`), { hash, svg: "<svg/>" });
  return batch;
}
test("icon edits and deletion retain immutable SVG revisions", async () => {
  const database = db("alice"), firstHash = "e".repeat(64), secondHash = "f".repeat(64);
  await assertSucceeds(iconPublication(database, 1, event, firstHash).commit());
  await assertSucceeds(iconPublication(database, 2, "d".repeat(32), secondHash).commit());
  await assertSucceeds(iconPublication(database, 3, "e".repeat(32), secondHash, true, false).commit());
  assert.equal((await getDoc(doc(db("bob"), `families/${family}/events/${event}`))).data().hash, firstHash);
  assert.equal((await getDoc(doc(db("bob"), `families/${family}/icons/custom_icon`))).data().deleted, true);
  await assertFails(updateDoc(doc(database, `families/${family}/iconAssets/${firstHash}`), { svg: "replaced" }));
});
test("icon metadata cannot point to a missing SVG revision", async () => {
  await assertFails(iconPublication(db("alice"), 1, event, "e".repeat(64), false, false).commit());
});
test("event product fields must match the canonical record", async () => {
  const database = db("alice"), batch = publication(database);
  batch.set(doc(database, `families/${family}/products/${product}`), { id: product, sequence: 1, eventId: event, authorUid: "alice", name: "Different", icon: "bag-shopping-svgrepo-com", deleted: false });
  await assertFails(batch.commit());
});
